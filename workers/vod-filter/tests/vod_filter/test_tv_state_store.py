from __future__ import annotations

import sys
from dataclasses import replace
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pytest


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.services.tv_state_store import TvRunLeaseUnavailable, TvStateStore


NOW = datetime(2026, 8, 15, 12, tzinfo=timezone.utc)


class Clock:
    def __init__(self) -> None:
        self.now = NOW

    def __call__(self) -> datetime:
        return self.now


def test_tv_state_store_keeps_ownership_runs_actions_and_lease_separate_from_movies(
    tmp_path: Path,
) -> None:
    database_path = tmp_path / "vod-filter.db"
    store = TvStateStore(database_path)
    lease = store.acquire_lease("test-run", "test-token")

    run_id = store.start_run("generation-1", lease)
    store.finish_run(run_id, "completed", lease)
    store.record_ownership("sonarr", 100, "worker")
    store.record_ownership("plex_watchlist", 101, "manual")
    store.record_action("generation-1:sonarr:100:1:sonarr_add", "sonarr_add", "completed")

    assert store.get_ownership() == (
        {"destination": "plex_watchlist", "tvdb_id": 101, "origin": "manual"},
        {"destination": "sonarr", "tvdb_id": 100, "origin": "worker"},
    )
    assert store.get_actions() == (
        {
            "action_id": "generation-1:sonarr:100:1:sonarr_add",
            "action": "sonarr_add",
            "status": "completed",
        },
    )
    assert store.get_runs() == ((run_id, "generation-1", "completed"),)

    with store.connection() as connection:
        assert connection.execute(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'movies'"
        ).fetchone() is None


def test_tv_state_store_lease_is_cross_connection_exclusive_and_exactly_released(
    tmp_path: Path,
) -> None:
    clock = Clock()
    database_path = tmp_path / "vod-filter.db"
    first_store = TvStateStore(database_path, clock=clock)
    second_store = TvStateStore(database_path, clock=clock)

    first = first_store.acquire_lease("worker-a", "token-a")
    with pytest.raises(TvRunLeaseUnavailable):
        second_store.acquire_lease("worker-b", "token-b")

    assert second_store.release_lease(replace(first, token="wrong-token")) is False
    with pytest.raises(TvRunLeaseUnavailable):
        second_store.acquire_lease("worker-b", "token-b")
    assert first_store.release_lease(first) is True
    second = second_store.acquire_lease("worker-b", "token-b")
    assert second.owner == "worker-b"


def test_tv_state_store_renews_live_lease_and_only_reclaims_after_twenty_minutes(
    tmp_path: Path,
) -> None:
    clock = Clock()
    database_path = tmp_path / "vod-filter.db"
    first_store = TvStateStore(database_path, clock=clock)
    second_store = TvStateStore(database_path, clock=clock)
    first = first_store.acquire_lease("worker-a", "token-a")
    abandoned_run_id = first_store.start_run("generation-abandoned", first)

    clock.now += timedelta(minutes=19)
    first = first_store.renew_lease(first)
    clock.now += timedelta(minutes=2)
    with pytest.raises(TvRunLeaseUnavailable):
        second_store.acquire_lease("worker-b", "token-b")

    clock.now += timedelta(minutes=19)
    reclaimed = second_store.acquire_lease("worker-b", "token-b")
    assert reclaimed.owner == "worker-b"
    assert first_store.get_runs() == (
        (abandoned_run_id, "generation-abandoned", "failed"),
    )
    assert first_store.release_lease(first) is False
    with pytest.raises(TvRunLeaseUnavailable):
        first_store.renew_lease(first)


def test_tv_state_store_removes_plex_ownership_after_successful_removal(tmp_path: Path) -> None:
    store = TvStateStore(tmp_path / "vod-filter.db")
    store.record_ownership("plex_watchlist", 101, "worker")

    store.remove_ownership("plex_watchlist", 101)

    assert store.get_ownership() == ()


def test_guarded_action_effect_is_atomic_and_rejects_a_lost_lease(tmp_path: Path) -> None:
    clock = Clock()
    database_path = tmp_path / "vod-filter.db"
    first_store = TvStateStore(database_path, clock=clock)
    second_store = TvStateStore(database_path, clock=clock)
    lease = first_store.acquire_lease("worker-a", "token-a")

    run_id = first_store.start_run("generation-1", lease)
    first_store.record_action_effect(
        lease,
        "generation-1:sonarr:100:1:sonarr_adoption_candidate",
        "sonarr_adoption_candidate",
        "completed",
        ownership=("sonarr", 100, "manual"),
    )

    assert first_store.get_actions() == (
        {
            "action_id": "generation-1:sonarr:100:1:sonarr_adoption_candidate",
            "action": "sonarr_adoption_candidate",
            "status": "completed",
        },
    )
    assert first_store.get_ownership() == (
        {"destination": "sonarr", "tvdb_id": 100, "origin": "manual"},
    )

    clock.now += timedelta(minutes=21)
    second_store.acquire_lease("worker-b", "token-b")
    with pytest.raises(TvRunLeaseUnavailable):
        first_store.record_action_effect(
            lease,
            "generation-1:plex_watchlist:101:1:plex_add",
            "plex_add",
            "completed",
            ownership=("plex_watchlist", 101, "worker"),
        )

    assert all(action["action"] != "plex_add" for action in first_store.get_actions())
    assert all(row["tvdb_id"] != 101 for row in first_store.get_ownership())
    # Expiry reclaim already closed the exact predecessor; cleanup is idempotent.
    assert first_store.mark_run_lease_lost(run_id, lease) is False
    assert first_store.get_runs() == ((run_id, "generation-1", "failed"),)


def test_expired_reclaim_does_not_poison_completed_run_terminal_reason(
    tmp_path: Path,
) -> None:
    clock = Clock()
    database_path = tmp_path / "vod-filter.db"
    first_store = TvStateStore(database_path, clock=clock)
    second_store = TvStateStore(database_path, clock=clock)
    lease = first_store.acquire_lease("worker-a", "token-a")
    run_id = first_store.start_run("generation-complete", lease)
    first_store.finish_run(run_id, "completed", lease)

    clock.now += timedelta(minutes=21)
    second_store.acquire_lease("worker-b", "token-b")

    assert first_store.get_runs() == ((run_id, "generation-complete", "completed"),)
    with first_store.connection() as connection:
        terminal_reason = connection.execute(
            "SELECT terminal_reason FROM tv_sync_run_claims WHERE run_id = ?",
            (run_id,),
        ).fetchone()["terminal_reason"]
    assert terminal_reason is None
