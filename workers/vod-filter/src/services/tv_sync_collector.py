"""Read one TV generation and all destination state without mutation."""

from __future__ import annotations

from src.models.tv_destination import TvCollectedState, TvOwnership


class TvSyncCollector:
    def __init__(self, *, backend_client, sonarr_client, plex_client, state_store, plex_library_name: str) -> None:
        self.backend_client = backend_client
        self.sonarr_client = sonarr_client
        self.plex_client = plex_client
        self.state_store = state_store
        self.plex_library_name = plex_library_name

    def collect(self) -> TvCollectedState:
        errors: list[str] = []
        snapshot = self._read("backend_snapshot", self.backend_client.fetch_tv_sync_snapshot, errors, None)
        sonarr = self._read("sonarr", self.sonarr_client.get_all_series, errors, ())
        sonarr_episode_ids = self._collect_sonarr_episode_ids(snapshot, sonarr, errors)
        watchlist = self._read("plex_watchlist", self.plex_client.get_watchlist_shows, errors, ())
        library = self._read(
            "plex_library",
            self._read_plex_library,
            errors,
            (),
        )
        ownership_rows = self._read("worker_ownership", self.state_store.get_ownership, errors, ())
        ownership: list[TvOwnership] = []
        try:
            ownership = [
                TvOwnership(row["destination"], row["tvdb_id"], row["origin"])
                for row in ownership_rows
            ]
        except Exception as error:
            errors.append(self._safe_error("worker_ownership", error))

        return TvCollectedState(
            snapshot=snapshot,
            sonarr_series=tuple(sonarr),
            sonarr_episode_ids_by_tvdb=sonarr_episode_ids,
            plex_watchlist=tuple(watchlist),
            plex_library_identities=frozenset(library),
            ownership=tuple(ownership),
            collection_errors=tuple(errors),
        )

    def _read_plex_library(self):
        complete_reader = getattr(self.plex_client, "get_library_shows", None)
        if callable(complete_reader):
            return complete_reader(self.plex_library_name)
        return self.plex_client.get_library_show_identities(self.plex_library_name)

    @staticmethod
    def _read(name: str, operation, errors: list[str], fallback):
        try:
            return operation()
        except Exception as error:
            errors.append(TvSyncCollector._safe_error(name, error))
            return fallback

    def _collect_sonarr_episode_ids(
        self,
        snapshot,
        series_rows,
        errors: list[str],
    ) -> tuple[tuple[int, int, int, int], ...]:
        try:
            requested_by_tvdb = self._requested_episode_positions(snapshot)
        except (AttributeError, TypeError, ValueError):
            errors.append("backend_snapshot: invalid_episode_positions")
            return ()
        mappings: list[tuple[int, int, int, int]] = []
        mapped_internal_episode_ids: set[int] = set()
        for series in series_rows:
            tvdb_id = getattr(series, "tvdb_id", None)
            if not isinstance(tvdb_id, int) or isinstance(tvdb_id, bool) or tvdb_id <= 0:
                continue
            requested_positions = requested_by_tvdb.get(tvdb_id)
            if not requested_positions:
                continue
            try:
                episode_ids = self.sonarr_client.get_episode_ids_by_tvdb(
                    series, requested_positions
                )
            except Exception as error:
                errors.append(self._safe_error(f"sonarr_episodes:{tvdb_id}", error))
                return ()
            try:
                if not isinstance(episode_ids, dict) or set(episode_ids) != set(
                    requested_positions
                ):
                    raise ValueError("invalid mapping")
                series_mappings: list[tuple[int, int, int, int]] = []
                series_internal_episode_ids: set[int] = set()
                for position, sonarr_episode_id in episode_ids.items():
                    if (
                        not isinstance(position, tuple)
                        or len(position) != 2
                        or any(
                            not isinstance(value, int)
                            or isinstance(value, bool)
                            or value <= 0
                            for value in position
                        )
                        or not isinstance(sonarr_episode_id, int)
                        or isinstance(sonarr_episode_id, bool)
                        or sonarr_episode_id <= 0
                    ):
                        raise ValueError("invalid mapping")
                    if (
                        sonarr_episode_id in mapped_internal_episode_ids
                        or sonarr_episode_id in series_internal_episode_ids
                    ):
                        raise ValueError("invalid mapping")
                    series_internal_episode_ids.add(sonarr_episode_id)
                    series_mappings.append(
                        (tvdb_id, position[0], position[1], sonarr_episode_id)
                    )
                mapped_internal_episode_ids.update(
                    mapping[3] for mapping in series_mappings
                )
                mappings.extend(series_mappings)
            except (AttributeError, TypeError, ValueError):
                errors.append(f"sonarr_episodes:{tvdb_id}: invalid_mapping")
                return ()
        return tuple(sorted(mappings))

    @staticmethod
    def _requested_episode_positions(snapshot) -> dict[int, tuple[tuple[int, int], ...]]:
        if snapshot is None:
            return {}
        result: dict[int, tuple[tuple[int, int], ...]] = {}
        seen_tvdb_ids: set[int] = set()
        for show in snapshot.shows:
            if show.identity_status != "verified":
                continue
            tvdb_id = show.tvdb_id
            if tvdb_id is None:
                continue
            if not isinstance(tvdb_id, int) or isinstance(tvdb_id, bool) or tvdb_id <= 0:
                raise ValueError("invalid TVDB identity")
            if tvdb_id in seen_tvdb_ids:
                raise ValueError("duplicate TVDB identity")
            seen_tvdb_ids.add(tvdb_id)
            positions: list[tuple[int, int]] = []
            seen_seasons: set[int] = set()
            for season in show.seasons:
                season_number = season.season_number
                if (
                    not isinstance(season_number, int)
                    or isinstance(season_number, bool)
                    or season_number <= 0
                    or season_number in seen_seasons
                ):
                    raise ValueError("invalid episode positions")
                seen_seasons.add(season_number)
                episode_numbers: set[int] = set()
                for episode in season.episodes:
                    if (
                        episode.season_number != season_number
                        or not isinstance(episode.episode_number, int)
                        or isinstance(episode.episode_number, bool)
                        or episode.episode_number <= 0
                        or episode.episode_number in episode_numbers
                    ):
                        raise ValueError("invalid episode positions")
                    episode_numbers.add(episode.episode_number)
                search_numbers = season.search_aired_unwatched_episode_numbers
                if (
                    not isinstance(search_numbers, tuple)
                    or any(
                        not isinstance(value, int)
                        or isinstance(value, bool)
                        or value <= 0
                        for value in search_numbers
                    )
                    or tuple(sorted(set(search_numbers))) != search_numbers
                    or not set(search_numbers).issubset(episode_numbers)
                ):
                    raise ValueError("invalid episode positions")
                positions.extend(
                    (season_number, episode_number)
                    for episode_number in search_numbers
                )
            exact_positions = tuple(sorted(positions))
            if len(exact_positions) != len(set(exact_positions)):
                raise ValueError("invalid episode positions")
            if not exact_positions:
                continue
            result[tvdb_id] = exact_positions
        return result

    @staticmethod
    def _safe_error(name: str, error: Exception) -> str:
        return f"{name}: {type(error).__name__}"
