from __future__ import annotations

import sys
from pathlib import Path
from types import SimpleNamespace


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.clients.sonarr_tv_client import SonarrSeries
from src.services.tv_sync_collector import TvSyncCollector


def snapshot():
    return SimpleNamespace(
        shows=(
            SimpleNamespace(
                tvdb_id=100,
                identity_status="verified",
                seasons=(
                    SimpleNamespace(
                        season_number=1,
                        search_aired_unwatched_episode_numbers=(1, 2),
                        episodes=(
                            SimpleNamespace(season_number=1, episode_number=2),
                            SimpleNamespace(season_number=1, episode_number=1),
                        ),
                    ),
                ),
            ),
        )
    )


class Backend:
    def __init__(self) -> None:
        self.calls = 0

    def fetch_tv_sync_snapshot(self):
        self.calls += 1
        return snapshot()


class Sonarr:
    def get_all_series(self):
        return [SonarrSeries(1, 100, "Example", True, {1: True}, {"id": 1, "tvdbId": 100})]

    def get_episode_ids_by_tvdb(self, series, requested_positions):
        assert series.tvdb_id == 100
        assert requested_positions == ((1, 1), (1, 2))
        return {(1, 2): 9002, (1, 1): 9001}


class Plex:
    def get_watchlist_shows(self):
        return ["watchlist"]

    def get_library_show_identities(self, name: str):
        assert name == "TV"
        return {"library"}


class State:
    def get_ownership(self):
        return [{"destination": "sonarr", "tvdb_id": 100, "origin": "worker"}]


def test_collector_uses_tvdb_and_positions_for_deterministic_sonarr_episode_mapping() -> None:
    backend = Backend()
    collected = TvSyncCollector(
        backend_client=backend,
        sonarr_client=Sonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert backend.calls == 1
    assert collected.sonarr_episode_ids_by_tvdb == (
        (100, 1, 1, 9001),
        (100, 1, 2, 9002),
    )
    assert collected.collection_errors == ()


def test_collector_fails_closed_when_position_mapping_is_incomplete() -> None:
    class IncompleteSonarr(Sonarr):
        def get_episode_ids_by_tvdb(self, series, requested_positions):
            return {(1, 1): 9001}

    collected = TvSyncCollector(
        backend_client=Backend(),
        sonarr_client=IncompleteSonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_episode_ids_by_tvdb == ()
    assert collected.collection_errors == ("sonarr_episodes:100: invalid_mapping",)


def test_collector_requests_only_exported_search_positions() -> None:
    class SearchOnlyBackend(Backend):
        def fetch_tv_sync_snapshot(self):
            return SimpleNamespace(
                shows=(
                    SimpleNamespace(
                        tvdb_id=100,
                        identity_status="verified",
                        seasons=(
                            SimpleNamespace(
                                season_number=1,
                                search_aired_unwatched_episode_numbers=(2,),
                                episodes=(
                                    SimpleNamespace(season_number=1, episode_number=1),
                                    SimpleNamespace(season_number=1, episode_number=2),
                                ),
                            ),
                        ),
                    ),
                )
            )

    class SearchOnlySonarr(Sonarr):
        def get_episode_ids_by_tvdb(self, series, requested_positions):
            assert requested_positions == ((1, 2),)
            return {(1, 2): 9002}

    collected = TvSyncCollector(
        backend_client=SearchOnlyBackend(),
        sonarr_client=SearchOnlySonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_episode_ids_by_tvdb == ((100, 1, 2, 9002),)
    assert collected.collection_errors == ()


def test_collector_records_one_error_when_sonarr_episode_read_throws() -> None:
    class ThrowingSonarr(Sonarr):
        def get_episode_ids_by_tvdb(self, series, requested_positions):
            raise RuntimeError("Private title secret-token raw-payload")

    collected = TvSyncCollector(
        backend_client=Backend(),
        sonarr_client=ThrowingSonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_episode_ids_by_tvdb == ()
    assert collected.collection_errors == ("sonarr_episodes:100: RuntimeError",)


def test_collector_fails_closed_on_cross_series_internal_episode_id_reuse() -> None:
    class DualBackend(Backend):
        def fetch_tv_sync_snapshot(self):
            return SimpleNamespace(
                shows=(
                    snapshot().shows[0],
                    SimpleNamespace(
                        tvdb_id=200,
                        identity_status="verified",
                        seasons=(
                            SimpleNamespace(
                                season_number=1,
                                search_aired_unwatched_episode_numbers=(1,),
                                episodes=(
                                    SimpleNamespace(season_number=1, episode_number=1),
                                ),
                            ),
                        ),
                    ),
                )
            )

    class ReusedEpisodeIdSonarr(Sonarr):
        def get_all_series(self):
            return [
                SonarrSeries(1, 100, "Example", True, {1: True}, {"id": 1, "tvdbId": 100}),
                SonarrSeries(2, 200, "Other", True, {1: True}, {"id": 2, "tvdbId": 200}),
            ]

        def get_episode_ids_by_tvdb(self, series, requested_positions):
            if series.tvdb_id == 100:
                return {position: 9000 + position[1] for position in requested_positions}
            return {position: 9001 for position in requested_positions}

    collected = TvSyncCollector(
        backend_client=DualBackend(),
        sonarr_client=ReusedEpisodeIdSonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_episode_ids_by_tvdb == ()
    assert collected.collection_errors == ("sonarr_episodes:200: invalid_mapping",)


def test_collector_does_not_invent_requested_coverage_for_show_without_episodes() -> None:
    class EmptyBackend(Backend):
        def fetch_tv_sync_snapshot(self):
            return SimpleNamespace(
                shows=(
                    SimpleNamespace(
                        tvdb_id=100,
                        identity_status="verified",
                        seasons=(),
                    ),
                )
            )

    class NoEpisodeReadSonarr(Sonarr):
        def get_episode_ids_by_tvdb(self, series, requested_positions):
            raise AssertionError("no episode coverage was requested")

    collected = TvSyncCollector(
        backend_client=EmptyBackend(),
        sonarr_client=NoEpisodeReadSonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_episode_ids_by_tvdb == ()
    assert collected.collection_errors == ()


def test_collector_redacts_boundary_exception_messages() -> None:
    class FailedSonarr(Sonarr):
        def get_all_series(self):
            raise RuntimeError("Private title secret-token raw-payload")

    collected = TvSyncCollector(
        backend_client=Backend(),
        sonarr_client=FailedSonarr(),
        plex_client=Plex(),
        state_store=State(),
        plex_library_name="TV",
    ).collect()

    assert collected.sonarr_series == ()
    assert collected.collection_errors == ("sonarr: RuntimeError",)
    assert "Private title" not in repr(collected.collection_errors)
    assert "secret-token" not in repr(collected.collection_errors)
