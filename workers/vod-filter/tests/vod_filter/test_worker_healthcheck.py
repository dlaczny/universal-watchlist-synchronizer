from __future__ import annotations

import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path
from types import SimpleNamespace

import pytest


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from healthcheck import check_heartbeat, write_heartbeat
import sync_tv
from src.services.tv_state_store import TvRunLeaseUnavailable


NOW = datetime(2026, 7, 11, 8, 0, tzinfo=timezone.utc)


def test_healthcheck_accepts_recent_completed_heartbeat(tmp_path: Path):
    path = tmp_path / "last-run.json"
    write_heartbeat(path, status="completed", exit_code=0, written_at=NOW)

    assert check_heartbeat(path, max_age_seconds=7200, now=NOW) is True
    assert not (tmp_path / "last-run.json.tmp").exists()


def test_healthcheck_rejects_stale_failed_or_malformed_heartbeat(tmp_path: Path):
    stale = tmp_path / "stale.json"
    failed = tmp_path / "failed.json"
    malformed = tmp_path / "malformed.json"
    write_heartbeat(
        stale,
        status="completed",
        exit_code=0,
        written_at=NOW - timedelta(seconds=7201),
    )
    write_heartbeat(failed, status="failed", exit_code=1, written_at=NOW)
    malformed.write_text("not-json", encoding="utf-8")

    assert check_heartbeat(stale, max_age_seconds=7200, now=NOW) is False
    assert check_heartbeat(failed, max_age_seconds=7200, now=NOW) is False
    assert check_heartbeat(malformed, max_age_seconds=7200, now=NOW) is False


def test_workflow_heartbeat_keeps_legacy_fields_and_requires_enabled_tv(tmp_path: Path):
    path = tmp_path / "last-run.json"
    write_heartbeat(
        path,
        workflow="movie_sync",
        status="completed",
        exit_code=0,
        written_at=NOW,
    )
    write_heartbeat(
        path,
        workflow="tv_sync",
        status="reconciliation",
        exit_code=0,
        written_at=NOW,
    )

    assert check_heartbeat(path, max_age_seconds=1800, now=NOW + timedelta(minutes=15))
    assert check_heartbeat(
        path,
        max_age_seconds=1800,
        now=NOW + timedelta(minutes=15),
        required_workflows=("movie_sync", "tv_sync"),
    )


def test_enabled_tv_health_rejects_missing_or_stale_tv_heartbeat(tmp_path: Path):
    path = tmp_path / "last-run.json"
    write_heartbeat(path, workflow="movie_sync", status="completed", exit_code=0, written_at=NOW)

    assert not check_heartbeat(
        path,
        max_age_seconds=1800,
        now=NOW + timedelta(minutes=15),
        required_workflows=("movie_sync", "tv_sync"),
    )


def test_expected_tv_lease_contention_preserves_healthy_owner_heartbeat(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    heartbeat_path = tmp_path / "last-run.json"
    write_heartbeat(
        heartbeat_path,
        workflow="tv_sync",
        status="reconciliation",
        exit_code=4,
        written_at=NOW,
    )
    original = heartbeat_path.read_bytes()

    class RejectingStore:
        def acquire_lease(self, owner: str, token: str):
            raise TvRunLeaseUnavailable("held")

    config = SimpleNamespace(
        validate=lambda: None,
        watchlist_source="watchlist_app",
        tv_sync_enabled=True,
        tv_sync_apply=True,
        tv_sync_adopt_existing_destinations=False,
        trakt_history_sync_apply=False,
        tv_sync_allow_season_file_deletion=False,
        tv_sync_allow_terminal_series_deletion=False,
        tv_sync_allow_no_recycle_bin_delete=False,
        tv_sync_max_snapshot_age_minutes=60,
        database_path=tmp_path / "vod-filter.db",
    )
    monkeypatch.setattr(sync_tv, "load_config", lambda: config)
    monkeypatch.setattr(sync_tv, "TvStateStore", lambda path: RejectingStore())
    monkeypatch.setattr(
        sync_tv,
        "PlexTvClient",
        lambda *args, **kwargs: (_ for _ in ()).throw(AssertionError("Plex boundary")),
    )
    monkeypatch.setattr(
        sync_tv,
        "SonarrTvClient",
        lambda *args, **kwargs: (_ for _ in ()).throw(AssertionError("Sonarr boundary")),
    )
    monkeypatch.setattr(
        sync_tv,
        "WatchlistAppClient",
        lambda *args, **kwargs: (_ for _ in ()).throw(AssertionError("backend boundary")),
    )

    exit_code = sync_tv.main(
        ["--apply", "--quiet", "--report-dir", str(tmp_path / "reports")]
    )

    assert exit_code == 3
    assert heartbeat_path.read_bytes() == original
    assert check_heartbeat(
        heartbeat_path,
        max_age_seconds=1800,
        now=NOW + timedelta(minutes=15),
        required_workflows=("tv_sync",),
    )
