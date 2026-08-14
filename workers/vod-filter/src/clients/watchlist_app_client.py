"""Client for consuming the watchlist-app backend API."""

from __future__ import annotations

import json
from datetime import datetime, timedelta
from typing import Any

import httpx
import structlog

from src.models.tv_sync import TvAvailability, TvEpisode, TvSeason, TvShow, TvSnapshot

logger = structlog.get_logger(__name__)

# The TV generation is a bounded machine contract, not a general-purpose JSON feed.
# These limits accommodate expected growth while preventing a compressed or deeply
# nested response from consuming unbounded worker memory or parser recursion.
TV_SNAPSHOT_MAX_BYTES = 32 * 1024 * 1024
TV_SNAPSHOT_MAX_DEPTH = 32
TV_SNAPSHOT_MAX_NODES = 1_000_000
TV_SNAPSHOT_READ_CHUNK_BYTES = 64 * 1024
TV_SOURCE_STATUS_MAX_CHARS = 128


class WatchlistAppError(Exception):
    """Raised when watchlist-app API data cannot be consumed safely."""


class _StrictJsonError(ValueError):
    """Internal marker for redacted strict-decoding failures."""


class WatchlistAppClient:
    """Small API client for the .NET watchlist-app backend."""

    def __init__(
        self,
        base_url: str,
        http_client: httpx.Client | None = None,
        timeout_seconds: int = 30,
        sync_timeout_seconds: int = 900,
        sync_key: str | None = None,
    ):
        self.base_url = base_url.rstrip("/")
        self.http_client = http_client or httpx.Client(timeout=timeout_seconds)
        self.sync_timeout_seconds = sync_timeout_seconds
        self.sync_key = sync_key

    def fetch_radarr_movie_export(self, sync_first: bool = False) -> list[dict[str, Any]]:
        """Fetch Radarr export movies and map them into workflow watchlist entries."""
        if sync_first:
            self._sync_movies()

        response = self.http_client.get(f"{self.base_url}/api/export/radarr/movies")
        try:
            response.raise_for_status()
        except httpx.HTTPStatusError as e:
            raise WatchlistAppError(
                f"watchlist-app Radarr export failed: HTTP {response.status_code}"
            ) from e

        payload = response.json()
        if not isinstance(payload, list):
            raise WatchlistAppError("watchlist-app Radarr export returned non-list JSON")

        movies = [self._map_export_item(item) for item in payload]
        logger.info("watchlist_app_export_fetched", count=len(movies))
        return movies

    def fetch_movie_watchlist(
        self,
        sync_first: bool = False,
        include_plex_only: bool = False,
    ) -> list[dict[str, Any]]:
        """Fetch backend movie watchlist rows for reconciliation."""
        if sync_first:
            self._sync_movies()

        response = self.http_client.get(
            f"{self.base_url}/api/watchlist",
            params={
                "collection": "movie",
                "availability": "plex,not_on_plex,unreleased,unknown_match",
                "sort": "title_asc",
            },
        )
        try:
            response.raise_for_status()
        except httpx.HTTPStatusError as e:
            raise WatchlistAppError(
                f"watchlist-app movie watchlist failed: HTTP {response.status_code}"
            ) from e

        payload = response.json()
        if not isinstance(payload, list):
            raise WatchlistAppError("watchlist-app movie watchlist returned non-list JSON")

        movies = []
        for item in payload:
            mapped = self._map_watchlist_item(item)
            if (
                not include_plex_only
                and mapped["source"] == "plex"
                and mapped["library_membership"] == "plex_only"
            ):
                continue
            movies.append(mapped)

        logger.info("watchlist_app_movie_watchlist_fetched", count=len(movies))
        return movies

    def fetch_movie_sync_snapshot(self, sync_first: bool = False) -> dict[str, Any]:
        """Fetch and strictly map the complete backend movie worker snapshot."""
        expected_snapshot_id = self._sync_movies() if sync_first else None

        response = self.http_client.get(
            f"{self.base_url}/api/export/movies/sync-state"
        )
        try:
            response.raise_for_status()
        except httpx.HTTPStatusError as e:
            raise WatchlistAppError(
                f"watchlist-app movie sync snapshot failed: HTTP {response.status_code}"
            ) from e

        try:
            payload = response.json()
        except ValueError as e:
            raise WatchlistAppError(
                "watchlist-app movie sync snapshot returned invalid JSON"
            ) from e

        if (
            not isinstance(payload, dict)
            or not isinstance(payload.get("movies"), list)
            or not isinstance(payload.get("watchedMovies"), list)
        ):
            raise WatchlistAppError(
                "watchlist-app movie sync snapshot returned invalid shape"
            )

        source_snapshot_id = payload.get("sourceSnapshotId")
        if not isinstance(source_snapshot_id, str) or not source_snapshot_id.strip():
            raise WatchlistAppError(
                "watchlist-app movie sync snapshot has invalid sourceSnapshotId"
            )
        if (
            expected_snapshot_id is not None
            and source_snapshot_id != expected_snapshot_id
        ):
            raise WatchlistAppError(
                "watchlist-app movie sync snapshot ID mismatch: "
                f"sync published {expected_snapshot_id}, export returned {source_snapshot_id}"
            )

        generated_at = self._parse_datetime(payload.get("generatedAt"), "generatedAt")
        last_sync_value = payload.get("lastSuccessfulMovieSyncAt")
        last_successful_sync_at = (
            self._parse_datetime(last_sync_value, "lastSuccessfulMovieSyncAt")
            if last_sync_value is not None
            else None
        )

        watched_movies = [
            self._map_watched_snapshot_item(item)
            for item in payload["watchedMovies"]
        ]
        lifecycle_event_ids = [
            movie["lifecycle_event_id"] for movie in watched_movies
        ]
        if len(lifecycle_event_ids) != len(set(lifecycle_event_ids)):
            raise WatchlistAppError(
                "watchlist-app movie sync snapshot has duplicate lifecycleEventId"
            )

        return {
            "source_snapshot_id": source_snapshot_id,
            "generated_at": generated_at,
            "last_successful_movie_sync_at": last_successful_sync_at,
            "movies": [self._map_sync_snapshot_item(item) for item in payload["movies"]],
            "watched_movies": watched_movies,
        }

    def fetch_tv_sync_snapshot(self) -> TvSnapshot:
        """Fetch and fail-closed parse the exact source-neutral TV schema v3."""
        try:
            with self.http_client.stream(
                "GET", f"{self.base_url}/api/export/tv/sync-state"
            ) as response:
                response.raise_for_status()
                chunks: list[bytes] = []
                byte_count = 0
                for chunk in response.iter_bytes(TV_SNAPSHOT_READ_CHUNK_BYTES):
                    byte_count += len(chunk)
                    if byte_count > TV_SNAPSHOT_MAX_BYTES:
                        raise WatchlistAppError(
                            "watchlist-app TV sync snapshot exceeds response limits"
                        )
                    chunks.append(chunk)
        except httpx.HTTPStatusError:
            raise WatchlistAppError(
                f"watchlist-app TV sync snapshot failed: HTTP {response.status_code}"
            ) from None
        except httpx.HTTPError:
            raise WatchlistAppError("watchlist-app TV sync snapshot request failed") from None

        payload = self._decode_tv_snapshot(b"".join(chunks))

        if not isinstance(payload, dict):
            raise WatchlistAppError("watchlist-app TV sync snapshot returned invalid shape")
        self._require_exact_shape(
            payload,
            {
                "schemaVersion",
                "generationId",
                "publishedAt",
                "generatedAt",
                "kind",
                "scrobWatchlistCount",
                "completedHistoryCount",
                "nextUpCount",
                "mutationCapable",
                "destinationSync",
                "healthReasons",
                "plexHistory",
                "shows",
                "cleanupAuthorizations",
            },
        )
        if payload["schemaVersion"] != "3":
            raise WatchlistAppError("watchlist-app TV sync snapshot has unsupported schemaVersion")

        destination_sync = payload["destinationSync"]
        self._require_exact_shape(destination_sync, {"capable", "blockers"})
        if destination_sync["capable"] is not True:
            raise WatchlistAppError("watchlist-app TV sync snapshot destinationSync incapable")
        if destination_sync["blockers"] != []:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid destinationSync")

        if payload["mutationCapable"] is not False:
            raise WatchlistAppError("watchlist-app TV sync snapshot mutationCapable must be false")
        if payload["healthReasons"] != [
            "plex_history_phase_not_implemented",
            "worker_tv_mutation_disabled",
        ]:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid healthReasons")
        self._validate_plex_history(payload["plexHistory"])
        if payload["cleanupAuthorizations"] != []:
            raise WatchlistAppError(
                "watchlist-app TV sync snapshot has invalid cleanupAuthorizations"
            )

        source_counts = tuple(
            self._nonnegative_int(payload[field], "source count")
            for field in ("scrobWatchlistCount", "completedHistoryCount", "nextUpCount")
        )
        shows = payload["shows"]
        if not isinstance(shows, list):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid shows")

        generated_at = self._parse_utc_datetime(payload["generatedAt"], "generatedAt")
        published_at = self._parse_utc_datetime(payload["publishedAt"], "publishedAt")
        if generated_at > published_at:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid publication time")
        mapped_shows = tuple(self._map_tv_show(show, generated_at) for show in shows)
        tmdb_ids = [show.tmdb_id for show in mapped_shows]
        tvdb_ids = [show.tvdb_id for show in mapped_shows if show.tvdb_id is not None]
        imdb_ids = [show.imdb_id for show in mapped_shows if show.imdb_id is not None]
        if len(tmdb_ids) != len(set(tmdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate TMDB ID")
        if len(tvdb_ids) != len(set(tvdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate TVDB ID")
        if len(imdb_ids) != len(set(imdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate IMDb ID")
        episodes = [
            episode
            for show in mapped_shows
            for season in show.seasons
            for episode in season.episodes
        ]
        episode_tmdb_ids = [episode.tmdb_episode_id for episode in episodes]
        episode_tvdb_ids = [episode.tvdb_id for episode in episodes if episode.tvdb_id is not None]
        if len(episode_tmdb_ids) != len(set(episode_tmdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode TMDB ID")
        if len(episode_tvdb_ids) != len(set(episode_tvdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode TVDB ID")
        if (
            source_counts[0] != sum(show.scrob_watchlist for show in mapped_shows)
            or source_counts[2] != sum(show.scrob_next_up for show in mapped_shows)
        ):
            raise WatchlistAppError(
                "watchlist-app TV sync snapshot has invalid sourceMembership counts"
            )

        generation_id = payload["generationId"]
        kind = payload["kind"]
        if not isinstance(generation_id, str) or not generation_id.strip():
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid generationId")
        if kind not in {"scheduled_full", "activity_full"}:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid kind")

        return TvSnapshot(
            schema_version="3",
            generation_id=generation_id,
            published_at=published_at,
            generated_at=generated_at,
            kind=kind,
            destination_capable=True,
            shows=mapped_shows,
            scrob_watchlist_count=source_counts[0],
            completed_history_count=source_counts[1],
            next_up_count=source_counts[2],
            health_reasons=tuple(payload["healthReasons"]),
        )

    def _sync_movies(self) -> str:
        headers = (
            {"X-Watchlist-Sync-Key": self.sync_key}
            if self.sync_key
            else None
        )
        response = self.http_client.post(
            f"{self.base_url}/api/sync/movies",
            headers=headers,
            timeout=self.sync_timeout_seconds,
        )
        try:
            response.raise_for_status()
        except httpx.HTTPStatusError as e:
            raise WatchlistAppError(
                f"watchlist-app sync failed: HTTP {response.status_code}"
            ) from e
        try:
            payload = response.json()
        except ValueError as e:
            raise WatchlistAppError("watchlist-app sync returned invalid JSON") from e

        letterboxd = payload.get("letterboxd") if isinstance(payload, dict) else None
        source_snapshot_id = (
            letterboxd.get("sourceSnapshotId")
            if isinstance(letterboxd, dict)
            else None
        )
        if not isinstance(source_snapshot_id, str) or not source_snapshot_id.strip():
            raise WatchlistAppError(
                "watchlist-app sync did not publish a Letterboxd sourceSnapshotId"
            )

        logger.info(
            "watchlist_app_sync_completed",
            source_snapshot_id=source_snapshot_id,
        )
        return source_snapshot_id

    @staticmethod
    def _parse_datetime(value: Any, field: str) -> datetime:
        if not isinstance(value, str) or not value.strip():
            raise WatchlistAppError(
                f"watchlist-app movie sync snapshot has invalid {field}"
            )
        try:
            parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError as e:
            raise WatchlistAppError(
                f"watchlist-app movie sync snapshot has invalid {field}"
            ) from e
        if parsed.tzinfo is None:
            raise WatchlistAppError(
                f"watchlist-app movie sync snapshot has timezone-free {field}"
            )
        return parsed

    @staticmethod
    def _parse_utc_datetime(value: Any, field: str, *, nullable: bool = False) -> datetime | None:
        if value is None and nullable:
            return None
        if not isinstance(value, str) or not value.strip():
            raise WatchlistAppError(f"watchlist-app TV sync snapshot has invalid {field}")
        try:
            parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError:
            raise WatchlistAppError(
                f"watchlist-app TV sync snapshot has invalid {field}"
            ) from None
        if parsed.tzinfo is None or parsed.utcoffset() != timedelta(0):
            raise WatchlistAppError(
                f"watchlist-app TV sync snapshot has non-UTC {field}"
            )
        return parsed

    @classmethod
    def _map_tv_show(cls, item: Any, generated_at: datetime) -> TvShow:
        cls._require_exact_shape(
            item,
            {
                "tmdbId", "tvdbId", "imdbId", "title", "year", "identityStatus",
                "sourceMembership", "lifecycleState", "lifecycleVersion", "sourceStatus",
                "aired", "completed", "lastWatchedEpisode", "nextEpisode", "sonarrDesired",
                "sonarrMonitoredDesired", "plexWatchlistDesired", "seasons",
                "polandAvailability", "anyRegularSeasonAvailability", "blockers",
            },
        )
        tmdb_id = cls._positive_int(item["tmdbId"], "TMDB ID")
        tvdb_id = item["tvdbId"]
        if tvdb_id is not None:
            tvdb_id = cls._positive_int(tvdb_id, "TVDB ID")
        identity_status = item["identityStatus"]
        if identity_status not in {"verified", "missing", "conflict"}:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid identityStatus")

        blockers = item["blockers"]
        expected_blockers = {
            "verified": [],
            "missing": ["identity_missing_tvdb"],
            "conflict": ["identity_conflict"],
        }[identity_status]
        identity_valid = (
            identity_status == "verified" and tvdb_id is not None
            or identity_status == "missing" and tvdb_id is None
            or identity_status == "conflict" and tvdb_id is not None
        )
        if not identity_valid or blockers != expected_blockers:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid identity contract")

        membership = item["sourceMembership"]
        cls._require_exact_shape(membership, {"scrobWatchlist", "scrobNextUp"})
        if not all(isinstance(membership[field], bool) for field in membership):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid sourceMembership")
        lifecycle_state = item["lifecycleState"]
        if lifecycle_state not in {"active", "caught_up", "source_removed"}:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid lifecycleState")
        if membership["scrobWatchlist"] and lifecycle_state != "active":
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid lifecycleState")
        source_status = item["sourceStatus"]
        if (
            not isinstance(source_status, str)
            or not source_status
            or len(source_status) > TV_SOURCE_STATUS_MAX_CHARS
            or source_status != source_status.strip().lower().replace(" ", "_")
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid sourceStatus")

        title = item["title"]
        if not isinstance(title, str) or not title.strip():
            raise WatchlistAppError("watchlist-app TV sync snapshot show has invalid title")
        year = item["year"]
        if year is not None:
            cls._positive_int(year, "year")
        imdb_id = item["imdbId"]
        if imdb_id is not None and not cls._is_imdb_id(imdb_id):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid IMDb ID")

        raw_seasons = item["seasons"]
        if not isinstance(raw_seasons, list):
            raise WatchlistAppError("watchlist-app TV sync snapshot show has invalid seasons")
        seasons = tuple(cls._map_tv_season(season, generated_at) for season in raw_seasons)
        season_numbers = [season.season_number for season in seasons]
        if len(season_numbers) != len(set(season_numbers)):
            raise WatchlistAppError("watchlist-app TV sync snapshot show has duplicate regular season")
        positions = {
            (episode.season_number, episode.episode_number): episode
            for season in seasons
            for episode in season.episodes
        }
        episode_contracts = {
            (episode["seasonNumber"], episode["episodeNumber"]): episode
            for season in raw_seasons
            for episode in season["episodes"]
        }
        if len(positions) != sum(len(season.episodes) for season in seasons):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode position")
        show_episode_tmdb_ids = [
            episode.tmdb_episode_id for season in seasons for episode in season.episodes
        ]
        show_episode_tvdb_ids = [
            episode.tvdb_id
            for season in seasons
            for episode in season.episodes
            if episode.tvdb_id is not None
        ]
        if len(show_episode_tmdb_ids) != len(set(show_episode_tmdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode TMDB ID")
        if len(show_episode_tvdb_ids) != len(set(show_episode_tvdb_ids)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode TVDB ID")

        aggregate = item["anyRegularSeasonAvailability"]
        states = [season.availability.state for season in seasons]
        expected_aggregate = (
            "available"
            if "available" in states
            else "confirmed_unavailable"
            if states and all(state == "confirmed_unavailable" for state in states)
            else "uncertain"
        )
        if aggregate != expected_aggregate:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid aggregate availability")

        last_watched = cls._map_tv_episode_reference(
            item["lastWatchedEpisode"], generated_at, positions, episode_contracts
        )
        next_episode = cls._map_tv_episode_reference(
            item["nextEpisode"], generated_at, positions, episode_contracts
        )
        if membership["scrobNextUp"] != (next_episode is not None):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid sourceMembership")
        if last_watched is not None and not last_watched.watched:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        if next_episode is not None and next_episode.watched:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")

        aired = cls._nonnegative_int(item["aired"], "aired count")
        completed = cls._nonnegative_int(item["completed"], "completed count")
        if completed > aired or aired != sum(
            1 for season in seasons for episode in season.episodes
            if episode.first_aired is not None and episode.first_aired <= generated_at
        ) or completed != sum(
            1 for season in seasons for episode in season.episodes if episode.watched
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid show episode counts")
        membership_present = membership["scrobWatchlist"] or membership["scrobNextUp"]
        if (
            membership_present and lifecycle_state != "active"
            or lifecycle_state == "caught_up"
            and (aired <= 0 or completed != aired)
            or lifecycle_state == "source_removed" and membership_present
            or (completed > 0) != (last_watched is not None)
            or next_episode is not None
            and (
                completed <= 0
                or next_episode.first_aired is None
                or next_episode.first_aired > generated_at
            )
        ):
            raise WatchlistAppError(
                "watchlist-app TV sync snapshot has invalid lifecycle summary"
            )
        lifecycle_version = cls._positive_int(item["lifecycleVersion"], "lifecycleVersion")
        cls._map_tv_availability(item["polandAvailability"], generated_at)

        expected_sonarr_desired = (
            lifecycle_state in {"active", "caught_up"}
            and identity_status == "verified"
            and tvdb_id is not None
        )
        for field in ("sonarrDesired", "sonarrMonitoredDesired", "plexWatchlistDesired"):
            if not isinstance(item[field], bool):
                raise WatchlistAppError("watchlist-app TV sync snapshot has invalid destination hint")
        expected_plex_desired = (
            (membership["scrobWatchlist"] or membership["scrobNextUp"])
            and aggregate == "available"
        )
        if (
            item["sonarrDesired"] != expected_sonarr_desired
            or item["sonarrMonitoredDesired"] != expected_sonarr_desired
            or item["plexWatchlistDesired"] != expected_plex_desired
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid destination hint")

        return TvShow(
            tmdb_id=tmdb_id,
            tvdb_id=tvdb_id,
            title=title,
            availability=cls._map_tv_availability(item["polandAvailability"], generated_at),
            seasons=seasons,
            next_episode_season=next_episode.season_number if next_episode is not None else None,
            imdb_id=imdb_id,
            identity_status=identity_status,
            scrob_watchlist=membership["scrobWatchlist"],
            scrob_next_up=membership["scrobNextUp"],
            lifecycle_state=lifecycle_state,
            source_status=source_status,
            any_regular_season_availability=aggregate,
            lifecycle_version=lifecycle_version,
            aired=aired,
            completed=completed,
            blockers=tuple(blockers),
        )

    @classmethod
    def _map_tv_season(cls, item: Any, generated_at: datetime) -> TvSeason:
        cls._require_exact_shape(
            item,
            {
                "seasonNumber", "aired", "completed", "monitoredDesired",
                "searchAiredUnwatchedEpisodes", "cleanupState", "polandAvailability", "episodes",
            },
        )
        season_number = cls._positive_int(item["seasonNumber"], "regular season number")
        if not isinstance(item["monitoredDesired"], bool) or item["cleanupState"] != "not_authorized":
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid season contract")
        raw_episodes = item["episodes"]
        if not isinstance(raw_episodes, list):
            raise WatchlistAppError("watchlist-app TV sync snapshot season has invalid episodes")
        episodes = tuple(
            cls._map_tv_episode(episode, season_number, generated_at) for episode in raw_episodes
        )
        episode_numbers = [episode.episode_number for episode in episodes]
        if len(episode_numbers) != len(set(episode_numbers)):
            raise WatchlistAppError("watchlist-app TV sync snapshot has duplicate episode position")
        aired = cls._nonnegative_int(item["aired"], "season aired count")
        completed = cls._nonnegative_int(item["completed"], "season completed count")
        expected_aired = sum(
            episode.first_aired is not None and episode.first_aired <= generated_at
            for episode in episodes
        )
        expected_completed = sum(episode.watched for episode in episodes)
        if aired != expected_aired or completed != expected_completed or completed > aired:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid season episode counts")
        search_positions = item["searchAiredUnwatchedEpisodes"]
        if not isinstance(search_positions, list) or any(
            isinstance(value, bool) or not isinstance(value, int) or value <= 0
            for value in search_positions
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        expected_search = sorted(
            episode.episode_number
            for episode in episodes
            if not episode.watched
            and episode.first_aired is not None
            and episode.first_aired <= generated_at
        )
        if search_positions != expected_search:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        return TvSeason(
            season_number=season_number,
            availability=cls._map_tv_availability(item["polandAvailability"], generated_at),
            episodes=episodes,
            search_aired_unwatched_episode_numbers=tuple(search_positions),
        )

    @classmethod
    def _map_tv_episode(
        cls,
        item: Any,
        season_number: int,
        generated_at: datetime,
    ) -> TvEpisode:
        cls._require_exact_shape(
            item,
            {
                "tmdbEpisodeId", "seasonNumber", "episodeNumber", "tvdbId", "title",
                "firstAired", "aired", "watched", "lastWatchedAt", "plexRatingKey",
                "watchedByConfiguredPlexAccount", "plexLastViewedAt",
            },
        )
        episode_season = cls._positive_int(item["seasonNumber"], "episode season number")
        if episode_season != season_number:
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has mismatched season")
        episode_number = cls._positive_int(item["episodeNumber"], "episode number")
        tvdb_id = item["tvdbId"]
        if tvdb_id is not None:
            tvdb_id = cls._positive_int(tvdb_id, "episode TVDB ID")
        title = item["title"]
        if title is not None and (not isinstance(title, str) or not title.strip()):
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid title")
        first_aired = cls._parse_utc_datetime(item["firstAired"], "firstAired", nullable=True)
        last_watched_at = cls._parse_utc_datetime(
            item["lastWatchedAt"], "lastWatchedAt", nullable=True
        )
        aired = item["aired"]
        watched = item["watched"]
        if not isinstance(aired, bool) or not isinstance(watched, bool):
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid status")
        if aired != (first_aired is not None and first_aired <= generated_at):
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid aired status")
        if not watched and last_watched_at is not None:
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid watched status")
        if last_watched_at is not None and last_watched_at > generated_at:
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid watched time")
        if any(
            item[field] is not None
            for field in (
                "plexRatingKey",
                "watchedByConfiguredPlexAccount",
                "plexLastViewedAt",
            )
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot episode has invalid Plex evidence")
        return TvEpisode(
            tmdb_episode_id=cls._positive_int(item["tmdbEpisodeId"], "episode TMDB ID"),
            season_number=episode_season,
            episode_number=episode_number,
            tvdb_id=tvdb_id,
            first_aired=first_aired,
            watched=watched,
            last_watched_at=last_watched_at,
        )

    @classmethod
    def _map_tv_episode_reference(
        cls,
        item: Any,
        generated_at: datetime,
        positions: dict[tuple[int, int], TvEpisode],
        episode_contracts: dict[tuple[int, int], dict[str, Any]],
    ) -> TvEpisode | None:
        if item is None:
            return None
        if not isinstance(item, dict):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        season_number = item.get("seasonNumber")
        episode_number = item.get("episodeNumber")
        if not isinstance(season_number, int) or not isinstance(episode_number, int):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        mapped = cls._map_tv_episode(item, season_number, generated_at)
        position = (season_number, episode_number)
        if (
            positions.get(position) != mapped
            or episode_contracts.get(position) != item
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid episode position coverage")
        return mapped

    @classmethod
    def _map_tv_availability(cls, item: Any, generated_at: datetime) -> TvAvailability:
        cls._require_exact_shape(item, {"state", "region", "fetchedAt", "link", "offers"})
        state = item["state"]
        if state not in {"available", "confirmed_unavailable", "stale", "unknown"}:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability state")
        if item["region"] != "PL":
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability region")
        fetched_at = cls._parse_utc_datetime(
            item["fetchedAt"], "availability fetchedAt", nullable=state == "unknown"
        )
        if fetched_at is not None and fetched_at > generated_at:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability time")
        link = item["link"]
        if link is not None and (not isinstance(link, str) or not link.strip()):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability link")
        offers = item["offers"]
        if not isinstance(offers, list):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability offers")
        seen_offers: set[tuple[int, str]] = set()
        categories: list[str] = []
        for offer in offers:
            cls._require_exact_shape(
                offer, {"providerId", "providerName", "category", "logoUrl"}
            )
            provider_id = cls._positive_int(offer["providerId"], "provider ID")
            provider_name = offer["providerName"]
            category = offer["category"]
            logo_url = offer["logoUrl"]
            if not isinstance(provider_name, str) or not provider_name.strip():
                raise WatchlistAppError("watchlist-app TV sync snapshot has invalid provider offer")
            if category not in {"flatrate", "free", "ads", "rent", "buy"}:
                raise WatchlistAppError("watchlist-app TV sync snapshot has invalid provider offer")
            if logo_url is not None and (not isinstance(logo_url, str) or not logo_url.strip()):
                raise WatchlistAppError("watchlist-app TV sync snapshot has invalid provider offer")
            if (provider_id, category) in seen_offers:
                raise WatchlistAppError("watchlist-app TV sync snapshot has invalid provider offer")
            seen_offers.add((provider_id, category))
            categories.append(category)
        if (
            state == "available" and (
                fetched_at is None or not any(value in {"flatrate", "free", "ads"} for value in categories)
            )
            or state == "confirmed_unavailable" and (
                fetched_at is None or any(value not in {"rent", "buy"} for value in categories)
            )
            or state == "unknown" and offers
            or state == "stale" and fetched_at is None
        ):
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid availability contract")
        return TvAvailability(state=state, region="PL", fetched_at=fetched_at)

    @classmethod
    def _validate_plex_history(cls, item: Any) -> None:
        cls._require_exact_shape(
            item,
            {
                "capable", "bootstrapComplete", "machineIdentifier", "accountId",
                "librarySectionId", "librarySectionTitle", "collectedAt", "watermark",
            },
        )
        if item != {
            "capable": False,
            "bootstrapComplete": False,
            "machineIdentifier": None,
            "accountId": None,
            "librarySectionId": None,
            "librarySectionTitle": None,
            "collectedAt": None,
            "watermark": None,
        }:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid plexHistory")

    @staticmethod
    def _require_exact_shape(item: Any, fields: set[str]) -> None:
        if not isinstance(item, dict) or set(item) != fields:
            raise WatchlistAppError("watchlist-app TV sync snapshot has invalid contract shape")

    @classmethod
    def _decode_tv_snapshot(cls, body: bytes) -> Any:
        try:
            text = body.decode("utf-8", errors="strict")
            cls._validate_json_lexical_depth(text)
            payload = json.loads(
                text,
                object_pairs_hook=cls._strict_json_object,
                parse_constant=cls._reject_json_constant,
            )
            cls._validate_json_tree_limits(payload)
            return payload
        except (UnicodeDecodeError, json.JSONDecodeError, _StrictJsonError, RecursionError):
            raise WatchlistAppError(
                "watchlist-app TV sync snapshot returned invalid JSON"
            ) from None

    @staticmethod
    def _strict_json_object(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
        result: dict[str, Any] = {}
        for key, value in pairs:
            if key in result:
                raise _StrictJsonError("duplicate JSON member")
            result[key] = value
        return result

    @staticmethod
    def _reject_json_constant(_value: str) -> Any:
        raise _StrictJsonError("nonstandard JSON constant")

    @staticmethod
    def _validate_json_lexical_depth(text: str) -> None:
        depth = 0
        in_string = False
        escaped = False
        for character in text:
            if in_string:
                if escaped:
                    escaped = False
                elif character == "\\":
                    escaped = True
                elif character == '"':
                    in_string = False
                continue
            if character == '"':
                in_string = True
            elif character in "[{":
                depth += 1
                if depth > TV_SNAPSHOT_MAX_DEPTH:
                    raise _StrictJsonError("JSON nesting limit")
            elif character in "]}":
                depth -= 1
                if depth < 0:
                    raise _StrictJsonError("unbalanced JSON container")
        if in_string or depth != 0:
            raise _StrictJsonError("incomplete JSON value")

    @staticmethod
    def _validate_json_tree_limits(payload: Any) -> None:
        nodes = 0
        stack: list[tuple[Any, int]] = [(payload, 1)]
        while stack:
            value, depth = stack.pop()
            nodes += 1
            if nodes > TV_SNAPSHOT_MAX_NODES or depth > TV_SNAPSHOT_MAX_DEPTH:
                raise _StrictJsonError("JSON tree limit")
            if isinstance(value, dict):
                stack.extend((nested, depth + 1) for nested in value.values())
            elif isinstance(value, list):
                stack.extend((nested, depth + 1) for nested in value)

    @staticmethod
    def _nonnegative_int(value: Any, label: str) -> int:
        if isinstance(value, bool) or not isinstance(value, int) or value < 0:
            raise WatchlistAppError(f"watchlist-app TV sync snapshot has invalid {label}")
        return value

    @staticmethod
    def _positive_int(value: Any, label: str) -> int:
        if isinstance(value, bool) or not isinstance(value, int) or value <= 0:
            raise WatchlistAppError(f"watchlist-app TV sync snapshot has invalid {label}")
        return value

    @staticmethod
    def _is_imdb_id(value: Any) -> bool:
        return (
            isinstance(value, str)
            and value.startswith("tt")
            and len(value) > 2
            and all("0" <= character <= "9" for character in value[2:])
        )

    @classmethod
    def _reject_credential_shaped_keys(cls, value: Any) -> None:
        if isinstance(value, dict):
            for key, nested_value in value.items():
                if not isinstance(key, str):
                    raise WatchlistAppError("watchlist-app TV sync snapshot has non-text JSON key")
                normalized = "".join(character for character in key.lower() if character.isalnum())
                if normalized != "cleanupauthorizations" and any(
                    marker in normalized
                    for marker in (
                        "token",
                        "secret",
                        "password",
                        "authorization",
                        "credential",
                        "apikey",
                        "privatekey",
                        "encryptionkey",
                        "signingkey",
                        "synckey",
                    )
                ):
                    raise WatchlistAppError(
                        "watchlist-app TV sync snapshot contains credential-shaped key"
                    )
                cls._reject_credential_shaped_keys(nested_value)
        elif isinstance(value, list):
            for item in value:
                cls._reject_credential_shaped_keys(item)

    @staticmethod
    def _map_sync_snapshot_item(item: Any) -> dict[str, Any]:
        if not isinstance(item, dict):
            raise WatchlistAppError("watchlist-app movie snapshot item is not an object")

        title = item.get("title")
        source_id = item.get("sourceId")
        metadata_status = item.get("metadataStatus")
        availability_status = item.get("availabilityStatus")
        eligibility_reason = item.get("radarrEligibilityReason")
        if not all(
            isinstance(value, str) and value.strip()
            for value in (
                title,
                source_id,
                metadata_status,
                availability_status,
                eligibility_reason,
            )
        ):
            raise WatchlistAppError(
                "watchlist-app movie snapshot item is missing required text fields"
            )

        tmdb_id = item.get("tmdbId")
        if tmdb_id is not None and (
            isinstance(tmdb_id, bool)
            or not isinstance(tmdb_id, int)
            or tmdb_id <= 0
        ):
            raise WatchlistAppError("watchlist-app movie snapshot item has invalid tmdbId")

        year = item.get("year")
        if year is not None and (
            isinstance(year, bool) or not isinstance(year, int)
        ):
            raise WatchlistAppError("watchlist-app movie snapshot item has invalid year")

        owned = item.get("ownedServiceAvailability")
        if not isinstance(owned, list) or not all(isinstance(value, str) for value in owned):
            raise WatchlistAppError(
                "watchlist-app movie snapshot item has invalid ownedServiceAvailability"
            )

        radarr_eligible = item.get("radarrEligible")
        if not isinstance(radarr_eligible, bool):
            raise WatchlistAppError(
                "watchlist-app movie snapshot item has invalid radarrEligible"
            )

        return {
            "tmdb_id": tmdb_id,
            "imdb_id": item.get("imdbId") or None,
            "title": title,
            "year": year,
            "source_id": source_id,
            "metadata_status": metadata_status,
            "availability_status": availability_status,
            "owned_service_availability": owned,
            "radarr_eligible": radarr_eligible,
            "radarr_eligibility_reason": eligibility_reason,
        }

    @classmethod
    def _map_watched_snapshot_item(cls, item: Any) -> dict[str, Any]:
        if not isinstance(item, dict):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item is not an object"
            )

        title = item.get("title")
        source_id = item.get("sourceId")
        lifecycle_event_id = item.get("lifecycleEventId")
        if not all(
            isinstance(value, str) and value.strip()
            for value in (title, source_id, lifecycle_event_id)
        ):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item is missing required text fields"
            )

        tmdb_id = item.get("tmdbId")
        if tmdb_id is not None and (
            isinstance(tmdb_id, bool)
            or not isinstance(tmdb_id, int)
            or tmdb_id <= 0
        ):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item has invalid tmdbId"
            )

        year = item.get("year")
        if year is not None and (isinstance(year, bool) or not isinstance(year, int)):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item has invalid year"
            )

        imdb_id = item.get("imdbId")
        if imdb_id is not None and (
            not isinstance(imdb_id, str) or not imdb_id.strip()
        ):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item has invalid imdbId"
            )

        lifecycle_version = item.get("lifecycleVersion")
        if (
            isinstance(lifecycle_version, bool)
            or not isinstance(lifecycle_version, int)
            or lifecycle_version <= 0
        ):
            raise WatchlistAppError(
                "watchlist-app watched movie snapshot item has invalid lifecycleVersion"
            )

        return {
            "tmdb_id": tmdb_id,
            "imdb_id": imdb_id,
            "title": title,
            "year": year,
            "source_id": source_id,
            "watched_at": cls._parse_datetime(item.get("watchedAt"), "watchedAt"),
            "lifecycle_version": lifecycle_version,
            "lifecycle_event_id": lifecycle_event_id,
        }

    @staticmethod
    def _map_export_item(item: Any) -> dict[str, Any]:
        if not isinstance(item, dict):
            raise WatchlistAppError("watchlist-app Radarr export item is not an object")

        title = item.get("title")
        release_year = item.get("release_year")
        watchlist_app_id = item.get("id")

        if not title or watchlist_app_id is None:
            raise WatchlistAppError("watchlist-app Radarr export item missing id/title")
        try:
            tmdb_id = int(watchlist_app_id)
        except (TypeError, ValueError) as e:
            raise WatchlistAppError(
                f"watchlist-app Radarr export item has invalid id: {watchlist_app_id}"
            ) from e
        if tmdb_id <= 0:
            raise WatchlistAppError(
                f"watchlist-app Radarr export item has invalid id: {watchlist_app_id}"
            )

        year = None
        if release_year not in (None, ""):
            try:
                year = int(release_year)
            except (TypeError, ValueError) as e:
                raise WatchlistAppError(
                    f"watchlist-app Radarr export item has invalid release_year: {release_year}"
                ) from e

        return {
            "title": title,
            "year": year,
            "tmdb_id": tmdb_id,
            "imdb_id": item.get("imdb_id") or None,
            "letterboxd_id": item.get("clean_title") or None,
            "watchlist_app_id": watchlist_app_id,
        }

    @staticmethod
    def _map_watchlist_item(item: Any) -> dict[str, Any]:
        if not isinstance(item, dict):
            raise WatchlistAppError("watchlist-app watchlist item is not an object")

        title = item.get("title")
        watchlist_app_id = item.get("id")
        source = item.get("source")
        source_id = item.get("sourceId")

        if not title or watchlist_app_id is None or not source:
            raise WatchlistAppError("watchlist-app watchlist item missing id/title/source")

        tmdb_id = None
        if source != "plex" and source_id not in (None, ""):
            try:
                parsed_source_id = int(source_id)
            except (TypeError, ValueError):
                parsed_source_id = None
            if parsed_source_id and parsed_source_id > 0:
                tmdb_id = parsed_source_id

        year = None
        release_year = item.get("year")
        if release_year not in (None, ""):
            try:
                year = int(release_year)
            except (TypeError, ValueError) as e:
                raise WatchlistAppError(
                    f"watchlist-app watchlist item has invalid year: {release_year}"
                ) from e

        owned_service_availability = item.get("ownedServiceAvailability") or []
        if not isinstance(owned_service_availability, list):
            raise WatchlistAppError(
                "watchlist-app watchlist item has invalid ownedServiceAvailability"
            )

        return {
            "title": title,
            "year": year,
            "tmdb_id": tmdb_id,
            "imdb_id": item.get("imdb_id") or item.get("imdbId") or None,
            "letterboxd_id": watchlist_app_id,
            "watchlist_app_id": watchlist_app_id,
            "source": source,
            "source_id": source_id,
            "availability_status": item.get("availabilityStatus") or None,
            "library_membership": item.get("libraryMembership") or None,
            "owned_service_availability": owned_service_availability,
        }
