from __future__ import annotations

import copy
import gzip
import json
import sys
from pathlib import Path

import httpx
import pytest


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.clients.watchlist_app_client import WatchlistAppClient, WatchlistAppError
from src.models.tv_sync import TvAvailability, TvEpisode, TvSeason, TvShow, TvSnapshot


def availability(state: str = "available") -> dict:
    offers = (
        [{"providerId": 8, "providerName": "Provider", "category": "flatrate", "logoUrl": None}]
        if state == "available"
        else []
    )
    return {
        "state": state,
        "region": "PL",
        "fetchedAt": None if state == "unknown" else "2026-08-05T09:50:00Z",
        "link": None,
        "offers": offers,
    }


def episode(
    tmdb_episode_id: int,
    season_number: int,
    episode_number: int,
    *,
    tvdb_id: int | None,
    watched: bool,
) -> dict:
    return {
        "tmdbEpisodeId": tmdb_episode_id,
        "seasonNumber": season_number,
        "episodeNumber": episode_number,
        "tvdbId": tvdb_id,
        "title": f"Private episode {episode_number}",
        "firstAired": f"2026-07-0{episode_number}T00:00:00Z",
        "aired": True,
        "watched": watched,
        "lastWatchedAt": "2026-07-03T00:00:00Z" if watched else None,
        "plexRatingKey": None,
        "watchedByConfiguredPlexAccount": None,
        "plexLastViewedAt": None,
    }


def valid_snapshot() -> dict:
    watched = episode(1001, 1, 1, tvdb_id=4001, watched=True)
    next_up = episode(1002, 1, 2, tvdb_id=4002, watched=False)
    return {
        "schemaVersion": "3",
        "generationId": "tv-generation-42",
        "publishedAt": "2026-08-05T10:00:00Z",
        "generatedAt": "2026-08-05T09:55:00Z",
        "kind": "scheduled_full",
        "scrobWatchlistCount": 1,
        "completedHistoryCount": 1,
        "nextUpCount": 1,
        "mutationCapable": False,
        "destinationSync": {"capable": True, "blockers": []},
        "healthReasons": ["plex_history_phase_not_implemented", "worker_tv_mutation_disabled"],
        "plexHistory": {
            "capable": False,
            "bootstrapComplete": False,
            "machineIdentifier": None,
            "accountId": None,
            "librarySectionId": None,
            "librarySectionTitle": None,
            "collectedAt": None,
            "watermark": None,
        },
        "shows": [
            {
                "tmdbId": 303,
                "tvdbId": 202,
                "imdbId": "tt1234567",
                "title": "Private show title",
                "year": 2025,
                "identityStatus": "verified",
                "sourceMembership": {"scrobWatchlist": True, "scrobNextUp": True},
                "lifecycleState": "active",
                "lifecycleVersion": 1,
                "sourceStatus": "returning_series",
                "aired": 2,
                "completed": 1,
                "lastWatchedEpisode": copy.deepcopy(watched),
                "nextEpisode": copy.deepcopy(next_up),
                "sonarrDesired": True,
                "sonarrMonitoredDesired": True,
                "plexWatchlistDesired": True,
                "seasons": [
                    {
                        "seasonNumber": 1,
                        "aired": 2,
                        "completed": 1,
                        "monitoredDesired": True,
                        "searchAiredUnwatchedEpisodes": [2],
                        "cleanupState": "not_authorized",
                        "polandAvailability": availability(),
                        "episodes": [watched, next_up],
                    }
                ],
                "polandAvailability": availability(),
                "anyRegularSeasonAvailability": "available",
                "blockers": [],
            }
        ],
        "cleanupAuthorizations": [],
    }


def response_client(payload: object) -> WatchlistAppClient:
    return WatchlistAppClient(
        base_url="http://watchlist.local/",
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda _request: httpx.Response(200, json=payload))
        ),
    )


def raw_response_client(content: bytes, *, headers: dict[str, str] | None = None) -> WatchlistAppClient:
    return WatchlistAppClient(
        base_url="http://watchlist.local/",
        http_client=httpx.Client(
            transport=httpx.MockTransport(
                lambda _request: httpx.Response(200, content=content, headers=headers)
            )
        ),
    )


def compact_snapshot_json() -> str:
    return json.dumps(valid_snapshot(), separators=(",", ":"))


def test_fetch_tv_sync_snapshot_returns_frozen_source_neutral_schema_v3() -> None:
    snapshot = response_client(valid_snapshot()).fetch_tv_sync_snapshot()

    assert snapshot == TvSnapshot(
        schema_version="3",
        generation_id="tv-generation-42",
        published_at=snapshot.published_at,
        generated_at=snapshot.generated_at,
        kind="scheduled_full",
        destination_capable=True,
        shows=(
            TvShow(
                tmdb_id=303,
                tvdb_id=202,
                title="Private show title",
                availability=TvAvailability("available", "PL", snapshot.generated_at.replace(minute=50)),
                seasons=(
                    TvSeason(
                        season_number=1,
                        availability=TvAvailability("available", "PL", snapshot.generated_at.replace(minute=50)),
                        episodes=(
                            TvEpisode(
                                tmdb_episode_id=1001,
                                season_number=1,
                                episode_number=1,
                                tvdb_id=4001,
                                first_aired=snapshot.shows[0].seasons[0].episodes[0].first_aired,
                                watched=True,
                                last_watched_at=snapshot.shows[0].seasons[0].episodes[0].last_watched_at,
                            ),
                            TvEpisode(
                                tmdb_episode_id=1002,
                                season_number=1,
                                episode_number=2,
                                tvdb_id=4002,
                                first_aired=snapshot.shows[0].seasons[0].episodes[1].first_aired,
                                watched=False,
                                last_watched_at=None,
                            ),
                        ),
                        search_aired_unwatched_episode_numbers=(2,),
                    ),
                ),
                next_episode_season=1,
                imdb_id="tt1234567",
                identity_status="verified",
                scrob_watchlist=True,
                scrob_next_up=True,
                lifecycle_state="active",
                source_status="returning_series",
                any_regular_season_availability="available",
                aired=2,
                completed=1,
            ),
        ),
        scrob_watchlist_count=1,
        completed_history_count=1,
        next_up_count=1,
        health_reasons=("plex_history_phase_not_implemented", "worker_tv_mutation_disabled"),
    )
    assert not hasattr(snapshot.shows[0], "trakt_id")
    assert not hasattr(snapshot.shows[0], "in_trakt_watchlist")
    assert not hasattr(snapshot.shows[0].seasons[0].episodes[0], "trakt_episode_id")
    with pytest.raises((AttributeError, TypeError)):
        snapshot.generation_id = "changed"  # type: ignore[misc]


def test_fetch_tv_sync_snapshot_rejects_invalid_json_without_payload_echo() -> None:
    client = WatchlistAppClient(
        base_url="http://watchlist.local",
        http_client=httpx.Client(
            transport=httpx.MockTransport(
                lambda _request: httpx.Response(200, content=b"private-title secret-token")
            )
        ),
    )

    with pytest.raises(WatchlistAppError) as raised:
        client.fetch_tv_sync_snapshot()

    assert "private-title" not in str(raised.value)
    assert "secret-token" not in str(raised.value)
    assert raised.value.__cause__ is None


@pytest.mark.parametrize(
    "raw_json",
    [
        lambda value: '{"schemaVersion":"2",' + value[1:],
        lambda value: value[:-1] + ',"schemaVersion":"2"}',
    ],
)
def test_fetch_tv_sync_snapshot_rejects_duplicate_root_member_in_both_orders(raw_json) -> None:
    body = raw_json(compact_snapshot_json()).encode("utf-8")

    with pytest.raises(WatchlistAppError, match="invalid JSON") as raised:
        raw_response_client(body).fetch_tv_sync_snapshot()

    assert raised.value.__cause__ is None


def test_fetch_tv_sync_snapshot_rejects_duplicate_nested_member() -> None:
    body = compact_snapshot_json().replace(
        '"destinationSync":{"capable":true,"blockers":[]}',
        '"destinationSync":{"capable":false,"capable":true,"blockers":[]}',
    )

    with pytest.raises(WatchlistAppError, match="invalid JSON") as raised:
        raw_response_client(body.encode("utf-8")).fetch_tv_sync_snapshot()

    assert raised.value.__cause__ is None


@pytest.mark.parametrize("constant", ["NaN", "Infinity", "-Infinity"])
def test_fetch_tv_sync_snapshot_rejects_nonstandard_json_constants(constant: str) -> None:
    body = compact_snapshot_json().replace('"year":2025', f'"year":{constant}')

    with pytest.raises(WatchlistAppError, match="invalid JSON") as raised:
        raw_response_client(body.encode("utf-8")).fetch_tv_sync_snapshot()

    assert raised.value.__cause__ is None


def test_fetch_tv_sync_snapshot_rejects_invalid_utf8_without_body_echo() -> None:
    body = b'{"schemaVersion":"private-title secret-token \xff"}'

    with pytest.raises(WatchlistAppError, match="invalid JSON") as raised:
        raw_response_client(body).fetch_tv_sync_snapshot()

    assert "private-title" not in str(raised.value)
    assert "secret-token" not in str(raised.value)
    assert raised.value.__cause__ is None


def test_fetch_tv_sync_snapshot_rejects_excessive_decompressed_bytes() -> None:
    payload = valid_snapshot()
    payload["shows"][0]["title"] = "x" * (32 * 1024 * 1024)
    compressed = gzip.compress(json.dumps(payload).encode("utf-8"))

    with pytest.raises(WatchlistAppError, match="response limits") as raised:
        raw_response_client(
            compressed, headers={"Content-Encoding": "gzip"}
        ).fetch_tv_sync_snapshot()

    assert raised.value.__cause__ is None


def test_fetch_tv_sync_snapshot_rejects_excessive_json_depth() -> None:
    body = ("[" * 33 + "0" + "]" * 33).encode("utf-8")

    with pytest.raises(WatchlistAppError, match="invalid JSON"):
        raw_response_client(body).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_rejects_excessive_aggregate_json_nodes() -> None:
    body = b"[" + b"0," * 1_000_000 + b"0]"

    with pytest.raises(WatchlistAppError, match="invalid JSON"):
        raw_response_client(body).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_depth_scan_ignores_brackets_inside_strings() -> None:
    payload = valid_snapshot()
    payload["shows"][0]["title"] = ('[{\\"}]' * 100) + " title"

    snapshot = raw_response_client(
        json.dumps(payload).encode("utf-8")
    ).fetch_tv_sync_snapshot()

    assert snapshot.shows[0].tmdb_id == 303


def test_fetch_tv_sync_snapshot_accepts_valid_largeish_generation() -> None:
    payload = valid_snapshot()
    source = payload["shows"][0]
    shows = []
    for index in range(150):
        show = changed_show(source, tmdb_id=1000 + index, episode_offset=(index + 1) * 10)
        show["tvdbId"] = 2000 + index
        show["imdbId"] = f"tt{3000 + index}"
        shows.append(show)
    payload["shows"] = shows
    payload["scrobWatchlistCount"] = len(shows)
    payload["completedHistoryCount"] = len(shows)
    payload["nextUpCount"] = len(shows)
    body = json.dumps(payload).encode("utf-8")

    snapshot = raw_response_client(body).fetch_tv_sync_snapshot()

    assert len(snapshot.shows) == 150


def test_fetch_tv_sync_snapshot_does_not_retain_invalid_timestamp_value() -> None:
    payload = valid_snapshot()
    payload["generatedAt"] = "private-title secret-token"

    with pytest.raises(WatchlistAppError) as raised:
        response_client(payload).fetch_tv_sync_snapshot()

    assert "private-title" not in str(raised.value)
    assert "secret-token" not in str(raised.value)
    assert raised.value.__cause__ is None


@pytest.mark.parametrize("schema_version", ["2", 3, None, "03", "4"])
def test_fetch_tv_sync_snapshot_accepts_only_exact_string_schema_version_3(schema_version) -> None:
    payload = valid_snapshot()
    payload["schemaVersion"] = schema_version

    with pytest.raises(WatchlistAppError, match="schemaVersion"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    ("path", "key"),
    [
        ((), "generatedAt"),
        (("destinationSync",), "blockers"),
        (("plexHistory",), "watermark"),
        (("shows", 0), "sourceMembership"),
        (("shows", 0, "sourceMembership"), "scrobNextUp"),
        (("shows", 0, "polandAvailability"), "offers"),
        (("shows", 0, "seasons", 0), "cleanupState"),
        (("shows", 0, "seasons", 0, "episodes", 0), "tmdbEpisodeId"),
        (("shows", 0, "seasons", 0, "polandAvailability", "offers", 0), "category"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_missing_contract_fields(path, key: str) -> None:
    payload = valid_snapshot()
    del nested(payload, path)[key]

    with pytest.raises(WatchlistAppError, match="invalid contract shape"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    "path",
    [
        (),
        ("destinationSync",),
        ("plexHistory",),
        ("shows", 0),
        ("shows", 0, "sourceMembership"),
        ("shows", 0, "polandAvailability"),
        ("shows", 0, "seasons", 0),
        ("shows", 0, "seasons", 0, "episodes", 0),
        ("shows", 0, "seasons", 0, "polandAvailability", "offers", 0),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_unknown_contract_fields_without_values(path) -> None:
    payload = valid_snapshot()
    nested(payload, path)["unexpectedCredential"] = "private-title secret-token"

    with pytest.raises(WatchlistAppError) as raised:
        response_client(payload).fetch_tv_sync_snapshot()

    assert "invalid contract shape" in str(raised.value)
    assert "private-title" not in str(raised.value)
    assert "secret-token" not in str(raised.value)


@pytest.mark.parametrize(
    ("path", "legacy_field", "value"),
    [
        (("shows", 0), "traktId", 101),
        (("shows", 0), "traktStatus", "ended"),
        (("shows", 0), "inTraktWatchlist", True),
        (("shows", 0, "seasons", 0, "episodes", 0), "traktEpisodeId", 1001),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_legacy_trakt_shaped_fields(path, legacy_field, value) -> None:
    payload = valid_snapshot()
    nested(payload, path)[legacy_field] = value

    with pytest.raises(WatchlistAppError, match="invalid contract shape"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    ("mutate", "reason"),
    [
        (lambda value: value.__setitem__("destinationSync", {"capable": False, "blockers": ["tv_generation_not_valid"]}), "destinationSync incapable"),
        (lambda value: value["healthReasons"].reverse(), "healthReasons"),
        (lambda value: value.__setitem__("mutationCapable", True), "mutationCapable"),
        (lambda value: value.__setitem__("cleanupAuthorizations", [{}]), "cleanupAuthorizations"),
        (lambda value: value.__setitem__("publishedAt", "not-a-timestamp"), "publishedAt"),
        (lambda value: value.__setitem__("generatedAt", "2026-08-05T09:55:00"), "UTC"),
        (lambda value: value.__setitem__("kind", "unknown"), "kind"),
        (lambda value: value.__setitem__("scrobWatchlistCount", -1), "source count"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_invalid_envelope_contracts(mutate, reason: str) -> None:
    payload = valid_snapshot()
    mutate(payload)

    with pytest.raises(WatchlistAppError, match=reason):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    ("field", "value"),
    [("scrobWatchlistCount", 0), ("nextUpCount", 0)],
)
def test_fetch_tv_sync_snapshot_rejects_source_count_membership_mismatch(
    field: str, value: int
) -> None:
    payload = valid_snapshot()
    payload[field] = value

    with pytest.raises(WatchlistAppError, match="sourceMembership counts"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    ("identity_status", "tvdb_id", "blockers"),
    [
        ("verified", None, []),
        ("missing", 202, ["identity_missing_tvdb"]),
        ("missing", None, []),
        ("conflict", None, ["identity_conflict"]),
        ("conflict", 202, []),
        ("legacy_unresolved", None, []),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_invalid_identity_and_blocker_combinations(
    identity_status: str, tvdb_id: int | None, blockers: list[str]
) -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    show["identityStatus"] = identity_status
    show["tvdbId"] = tvdb_id
    show["blockers"] = blockers

    with pytest.raises(WatchlistAppError, match="identity"):
        response_client(payload).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_preserves_valid_missing_and_conflict_identities() -> None:
    payload = valid_snapshot()
    missing = changed_show(payload["shows"][0], tmdb_id=304, episode_offset=10)
    missing.update({"tvdbId": None, "identityStatus": "missing", "blockers": ["identity_missing_tvdb"]})
    missing["imdbId"] = None
    missing.update({"sonarrDesired": False, "sonarrMonitoredDesired": False})
    for item in missing["seasons"][0]["episodes"]:
        item["tvdbId"] = None
    missing["lastWatchedEpisode"] = copy.deepcopy(missing["seasons"][0]["episodes"][0])
    missing["nextEpisode"] = copy.deepcopy(missing["seasons"][0]["episodes"][1])
    conflict = changed_show(missing, tmdb_id=305, episode_offset=10)
    conflict.update({"tvdbId": 205, "identityStatus": "conflict", "blockers": ["identity_conflict"]})
    conflict.update({"sonarrDesired": False, "sonarrMonitoredDesired": False})
    payload["shows"] = [missing, conflict]
    payload["scrobWatchlistCount"] = 2
    payload["completedHistoryCount"] = 2
    payload["nextUpCount"] = 2

    snapshot = response_client(payload).fetch_tv_sync_snapshot()

    assert [(show.identity_status, show.tvdb_id) for show in snapshot.shows] == [
        ("missing", None),
        ("conflict", 205),
    ]


def test_fetch_tv_sync_snapshot_rejects_duplicate_normalized_imdb_show_identity() -> None:
    payload = valid_snapshot()
    duplicate = changed_show(payload["shows"][0], tmdb_id=304, episode_offset=10)
    duplicate["tvdbId"] = 203
    payload["shows"].append(duplicate)
    payload["scrobWatchlistCount"] = 2
    payload["completedHistoryCount"] = 2
    payload["nextUpCount"] = 2

    with pytest.raises(WatchlistAppError, match="duplicate IMDb ID"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize("imdb_id", ["TT1234567", " tt1234567 ", "tt１２３４５６７"])
def test_fetch_tv_sync_snapshot_rejects_noncanonical_imdb_format(imdb_id: str) -> None:
    payload = valid_snapshot()
    payload["shows"][0]["imdbId"] = imdb_id

    with pytest.raises(WatchlistAppError, match="invalid IMDb ID"):
        response_client(payload).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_accepts_backend_normalized_imdb_zero_suffix() -> None:
    payload = valid_snapshot()
    payload["shows"][0]["imdbId"] = "tt0"

    snapshot = response_client(payload).fetch_tv_sync_snapshot()

    assert snapshot.shows[0].imdb_id == "tt0"


@pytest.mark.parametrize(
    ("mutate", "reason"),
    [
        (lambda value: value["shows"].append(copy.deepcopy(value["shows"][0])), "duplicate TMDB ID"),
        (lambda value: value["shows"].append(changed_show(value["shows"][0], tmdb_id=304, episode_offset=10)), "duplicate TVDB ID"),
        (lambda value: value["shows"][0].__setitem__("tmdbId", 0), "TMDB ID"),
        (lambda value: value["shows"][0].__setitem__("sourceMembership", {"scrobWatchlist": 1, "scrobNextUp": True}), "sourceMembership"),
        (lambda value: value["shows"][0]["sourceMembership"].__setitem__("scrobNextUp", False), "sourceMembership"),
        (lambda value: value["shows"][0].__setitem__("lifecycleState", "reactivated"), "lifecycleState"),
        (lambda value: value["shows"][0].__setitem__("lifecycleState", "terminal_cleanup_pending"), "lifecycleState"),
        (lambda value: value["shows"][0].__setitem__("lifecycleState", "caught_up"), "lifecycleState"),
        (lambda value: value["shows"][0].__setitem__("sourceStatus", "returning series"), "sourceStatus"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_invalid_show_contracts(mutate, reason: str) -> None:
    payload = valid_snapshot()
    mutate(payload)

    with pytest.raises(WatchlistAppError, match=reason):
        response_client(payload).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_accepts_future_normalized_source_status() -> None:
    payload = valid_snapshot()
    payload["shows"][0]["sourceStatus"] = "post_production"

    snapshot = response_client(payload).fetch_tv_sync_snapshot()

    assert snapshot.shows[0].source_status == "post_production"


def test_fetch_tv_sync_snapshot_rejects_excessive_source_status() -> None:
    payload = valid_snapshot()
    payload["shows"][0]["sourceStatus"] = "x" * 129

    with pytest.raises(WatchlistAppError, match="sourceStatus"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    "mutate",
    [
        lambda value: value["shows"][0].__setitem__("lastWatchedEpisode", None),
        lambda value: make_future_next_episode(value["shows"][0]),
        lambda value: make_next_up_without_completed_history(value["shows"][0]),
        lambda value: make_caught_up_with_next_up(value["shows"][0]),
        lambda value: make_source_removed_with_next_up(value["shows"][0]),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_impossible_lifecycle_summaries(mutate) -> None:
    payload = valid_snapshot()
    mutate(payload)

    with pytest.raises(WatchlistAppError, match="lifecycle summary"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize(
    ("mutate", "reason"),
    [
        (lambda value: value["shows"][0]["seasons"][0].__setitem__("seasonNumber", 0), "regular season"),
        (lambda value: value["shows"][0]["seasons"][0]["episodes"][0].__setitem__("seasonNumber", 0), "episode season"),
        (lambda value: value["shows"][0]["seasons"][0]["episodes"][0].__setitem__("episodeNumber", 0), "episode number"),
        (lambda value: value["shows"][0]["seasons"][0]["episodes"][1].__setitem__("tmdbEpisodeId", 1001), "duplicate episode TMDB ID"),
        (lambda value: value["shows"][0]["seasons"][0]["episodes"][1].__setitem__("tvdbId", 4001), "duplicate episode TVDB ID"),
        (lambda value: value["shows"][0]["seasons"][0]["episodes"][1].__setitem__("episodeNumber", 1), "duplicate episode position"),
        (lambda value: value["shows"][0].__setitem__("anyRegularSeasonAvailability", "confirmed_unavailable"), "aggregate availability"),
        (lambda value: value["shows"][0]["seasons"][0]["polandAvailability"].__setitem__("state", "unsupported"), "availability state"),
        (lambda value: value["shows"][0]["seasons"][0].__setitem__("searchAiredUnwatchedEpisodes", [3]), "episode position coverage"),
        (lambda value: value["shows"][0].__setitem__("nextEpisode", episode(9999, 2, 1, tvdb_id=9998, watched=False)), "episode position coverage"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_invalid_episode_and_availability_contracts(mutate, reason: str) -> None:
    payload = valid_snapshot()
    mutate(payload)

    with pytest.raises(WatchlistAppError, match=reason):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize("first_aired", [None, "2026-09-01T00:00:00Z"])
def test_fetch_tv_sync_snapshot_accepts_watched_fact_without_aired_schedule(
    first_aired: str | None,
) -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    watched = show["seasons"][0]["episodes"][0]
    watched["firstAired"] = first_aired
    watched["aired"] = False
    show["seasons"][0]["aired"] = 1
    show["aired"] = 1
    show["lastWatchedEpisode"] = copy.deepcopy(watched)

    snapshot = response_client(payload).fetch_tv_sync_snapshot()

    assert snapshot.shows[0].seasons[0].episodes[0].watched is True


def test_fetch_tv_sync_snapshot_rejects_completed_count_above_aired_aggregate() -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    watched, next_episode = show["seasons"][0]["episodes"]
    watched["firstAired"] = None
    watched["aired"] = False
    next_episode["firstAired"] = "2026-09-01T00:00:00Z"
    next_episode["aired"] = False
    show["seasons"][0]["aired"] = 0
    show["seasons"][0]["searchAiredUnwatchedEpisodes"] = []
    show["aired"] = 0
    show["lastWatchedEpisode"] = copy.deepcopy(watched)
    show["nextEpisode"] = None
    show["sourceMembership"]["scrobNextUp"] = False
    payload["nextUpCount"] = 0

    with pytest.raises(WatchlistAppError, match="season episode counts"):
        response_client(payload).fetch_tv_sync_snapshot()


def test_fetch_tv_sync_snapshot_rejects_show_aired_aggregate_mismatch() -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    watched = show["seasons"][0]["episodes"][0]
    watched["firstAired"] = None
    watched["aired"] = False
    show["seasons"][0]["aired"] = 1
    show["lastWatchedEpisode"] = copy.deepcopy(watched)

    with pytest.raises(WatchlistAppError, match="show episode counts"):
        response_client(payload).fetch_tv_sync_snapshot()


@pytest.mark.parametrize("reference", ["lastWatchedEpisode", "nextEpisode"])
@pytest.mark.parametrize(
    ("field", "value"),
    [
        ("title", "Private title mismatch"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_lossy_episode_reference_mismatch(
    reference: str, field: str, value
) -> None:
    payload = valid_snapshot()
    payload["shows"][0][reference][field] = value

    with pytest.raises(WatchlistAppError, match="episode position coverage") as raised:
        response_client(payload).fetch_tv_sync_snapshot()

    assert "Private title mismatch" not in str(raised.value)
    assert "private-rating-key" not in str(raised.value)


@pytest.mark.parametrize(
    ("field", "value"),
    [
        ("plexRatingKey", "private-rating-key"),
        ("watchedByConfiguredPlexAccount", False),
        ("plexLastViewedAt", "2026-07-03T00:00:00Z"),
    ],
)
def test_fetch_tv_sync_snapshot_rejects_locked_plex_episode_evidence(
    field: str, value
) -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    watched = show["seasons"][0]["episodes"][0]
    watched[field] = value
    show["lastWatchedEpisode"] = copy.deepcopy(watched)

    with pytest.raises(WatchlistAppError, match="Plex evidence") as raised:
        response_client(payload).fetch_tv_sync_snapshot()

    assert "private-rating-key" not in str(raised.value)


def test_fetch_tv_sync_snapshot_accepts_exact_episode_references_with_null_plex_evidence() -> None:
    payload = valid_snapshot()
    show = payload["shows"][0]
    watched = show["seasons"][0]["episodes"][0]
    watched["title"] = "Private watched title"
    next_episode = show["seasons"][0]["episodes"][1]
    next_episode["title"] = "Private next title"
    show["lastWatchedEpisode"] = copy.deepcopy(watched)
    show["nextEpisode"] = copy.deepcopy(next_episode)

    snapshot = response_client(payload).fetch_tv_sync_snapshot()

    assert snapshot.shows[0].tmdb_id == 303


def nested(value, path):
    result = value
    for component in path:
        result = result[component]
    return result


def changed_show(source: dict, *, tmdb_id: int, episode_offset: int) -> dict:
    result = copy.deepcopy(source)
    result["tmdbId"] = tmdb_id
    for item in result["seasons"][0]["episodes"]:
        item["tmdbEpisodeId"] += episode_offset
        if item["tvdbId"] is not None:
            item["tvdbId"] += episode_offset
    result["lastWatchedEpisode"] = copy.deepcopy(result["seasons"][0]["episodes"][0])
    result["nextEpisode"] = copy.deepcopy(result["seasons"][0]["episodes"][1])
    return result


def make_future_next_episode(show: dict) -> None:
    next_episode = show["seasons"][0]["episodes"][1]
    next_episode["firstAired"] = "2026-09-01T00:00:00Z"
    next_episode["aired"] = False
    show["seasons"][0]["aired"] = 1
    show["seasons"][0]["searchAiredUnwatchedEpisodes"] = []
    show["aired"] = 1
    show["nextEpisode"] = copy.deepcopy(next_episode)


def make_next_up_without_completed_history(show: dict) -> None:
    watched = show["seasons"][0]["episodes"][0]
    watched["watched"] = False
    watched["lastWatchedAt"] = None
    show["seasons"][0]["completed"] = 0
    show["seasons"][0]["searchAiredUnwatchedEpisodes"] = [1, 2]
    show["completed"] = 0
    show["lastWatchedEpisode"] = None


def make_caught_up_with_next_up(show: dict) -> None:
    show["sourceMembership"]["scrobWatchlist"] = False
    show["lifecycleState"] = "caught_up"


def make_source_removed_with_next_up(show: dict) -> None:
    show["sourceMembership"]["scrobWatchlist"] = False
    show["lifecycleState"] = "source_removed"
    show["sonarrDesired"] = False
    show["sonarrMonitoredDesired"] = False
