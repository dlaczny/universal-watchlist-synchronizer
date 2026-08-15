from __future__ import annotations

import json
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path
from types import SimpleNamespace
from types import MappingProxyType

import pytest

import sync_tv
from src.models.tv_destination import TvCollectedState, TvDecision, TvPlan
from src.models.tv_sync import TvSnapshot
from src.services.tv_state_store import TvRunLeaseUnavailable, TvStateStore
from sync_tv import execute_tv_sync, parse_args


NOW = datetime(2026, 7, 26, 12, tzinfo=timezone.utc)


class FakeCollector:
    def collect(self):
        return TvCollectedState(
            TvSnapshot("3", "generation-1", NOW, NOW, "scheduled_full", True, ()),
            (), (), (), frozenset(), (), (),
        )


class FakeStateStore:
    def __init__(self) -> None:
        self.finished: list[tuple[int, str]] = []
        self.events: list[str] = []

    def acquire_lease(self, owner: str, token: str):
        self.events.append("acquire")
        return SimpleNamespace(owner=owner, token=token)

    def renew_lease(self, lease):
        self.events.append("renew")
        return lease

    def release_lease(self, lease) -> bool:
        self.events.append("release")
        return True

    def start_run(self, generation_id: str, lease) -> int:
        assert generation_id == "generation-1"
        return 3

    def finish_run(self, run_id: int, status: str, lease) -> None:
        self.finished.append((run_id, status))

    def mark_run_lease_lost(self, run_id: int, lease) -> bool:
        self.finished.append((run_id, "failed"))
        return True


class FakeExecutor:
    def execute(self, plan, blockers, apply, adopt, lease_guard=None):
        from src.services.tv_destination_executor import TvDestinationExecutionResult
        return TvDestinationExecutionResult(plan, ("dry_run",), ())


def test_execute_tv_sync_allows_report_only_apply_blocker_and_writes_reports(tmp_path: Path) -> None:
    store = FakeStateStore()
    result = execute_tv_sync(
        collector=FakeCollector(),
            planner=lambda collected: TvPlan(
                "generation-1",
                (
                    TvDecision(
                        "a",
                        "plex_watchlist",
                        "plex_add",
                        100,
                        1,
                        "safe",
                        title="Example",
                    ),
                ),
                MappingProxyType({}),
                (),
                True,
            ),
        executor=FakeExecutor(),
        state_store=store,
        policy=__import__("src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]).TvSyncPolicy(enabled=True, apply_enabled=False),
        apply_requested=False,
        report_dir=tmp_path,
        now=NOW,
    )

    assert result.exit_code == 0
    assert result.blockers == ("tv_apply_disabled",)
    assert result.json_path.exists()
    assert store.finished == [(3, "completed")]
    assert result.run_state == "report_only_pending"
    assert result.converged is False


def test_parse_args_supports_required_tv_flags() -> None:
    args = parse_args(["--apply", "--report-dir", "reports", "--quiet", "--once"])

    assert args.apply is True
    assert args.report_dir == "reports"
    assert args.quiet is True
    assert args.once is True


def test_apply_exit_contract_requires_fresh_recollection_and_final_report(tmp_path: Path) -> None:
    class ApplyingExecutor:
        def execute(self, plan, blockers, apply, adopt, lease_guard=None):
            from src.services.tv_destination_executor import TvDestinationExecutionResult

            assert apply is True
            return TvDestinationExecutionResult(
                plan,
                ("completed",),
                (),
                attempted_plex_mutations=1,
                successful_plex_mutations=1,
                recollection_required=True,
            )

    result = execute_tv_sync(
        collector=FakeCollector(),
        planner=lambda collected: TvPlan(
            "generation-1",
            (
                TvDecision(
                    "a",
                    "plex_watchlist",
                    "plex_add",
                    100,
                    1,
                    "safe",
                    title="Example",
                ),
            ),
            MappingProxyType({}),
            (),
            True,
        ),
        executor=ApplyingExecutor(),
        state_store=FakeStateStore(),
        policy=__import__(
            "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
        ).TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path,
        now=NOW,
    )

    assert result.exit_code == 4
    assert result.run_state == "recollection_required"
    assert result.recollection_required is True
    assert result.final_report_required is True
    assert result.converged is False


def test_uncertain_remote_effect_requires_recollection_instead_of_partial_failure(
    tmp_path: Path,
) -> None:
    class UncertainExecutor:
        def execute(self, plan, blockers, apply, adopt, lease_guard=None):
            from src.services.tv_destination_executor import TvDestinationExecutionResult

            assert apply is True
            return TvDestinationExecutionResult(
                plan,
                ("uncertain_effect", "blocked_uncertain_effect"),
                ("first-action: uncertain_effect",),
                attempted_plex_mutations=1,
                recollection_required=True,
                uncertain_effect=True,
            )

    result = execute_tv_sync(
        collector=FakeCollector(),
        planner=lambda collected: TvPlan(
            "generation-1",
            (
                TvDecision(
                    "first-action",
                    "plex_watchlist",
                    "plex_add",
                    100,
                    None,
                    "desired",
                    tmdb_id=200,
                    title="First",
                ),
                TvDecision(
                    "second-action",
                    "plex_watchlist",
                    "plex_add",
                    101,
                    None,
                    "desired",
                    tmdb_id=201,
                    title="Second",
                ),
            ),
            MappingProxyType({}),
            (),
            True,
        ),
        executor=UncertainExecutor(),
        state_store=FakeStateStore(),
        policy=__import__(
            "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
        ).TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path,
        now=NOW,
    )

    assert result.exit_code == 4
    assert result.run_state == "recollection_required"
    assert result.recollection_required is True
    payload = json.loads(result.json_path.read_text(encoding="utf-8"))
    assert payload["execution_errors"] == ["first-action: uncertain_effect"]


def test_execute_tv_sync_rejects_concurrent_run_before_any_boundary_or_run_state(
    tmp_path: Path,
) -> None:
    database_path = tmp_path / "vod-filter.db"
    store = TvStateStore(database_path, clock=lambda: NOW)
    held = store.acquire_lease("other-run", "other-token")
    boundary_calls: list[str] = []

    class ForbiddenCollector:
        def collect(self):
            boundary_calls.append("collect")
            raise AssertionError("concurrent run must not collect")

    result = execute_tv_sync(
        collector=ForbiddenCollector(),
        planner=lambda collected: (_ for _ in ()).throw(AssertionError("must not plan")),
        executor=FakeExecutor(),
        state_store=store,
        policy=__import__(
            "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
        ).TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path / "reports",
        now=NOW,
    )

    assert result.exit_code == 3
    assert result.blockers == ("tv_run_lease_unavailable",)
    assert result.run_state == "blocked"
    assert boundary_calls == []
    assert store.get_runs() == ()
    assert store.get_actions() == ()
    assert store.get_ownership() == ()
    assert result.json_path.exists()
    payload = json.loads(result.json_path.read_text(encoding="utf-8"))
    assert payload["blockers"] == ["tv_run_lease_unavailable"]
    serialized = result.json_path.read_text(encoding="utf-8")
    assert "other-run" not in serialized
    assert "other-token" not in serialized
    assert store.release_lease(held) is True


def test_simultaneous_same_clock_lease_losers_get_distinct_redacted_reports(
    tmp_path: Path,
) -> None:
    database_path = tmp_path / "vod-filter.db"
    store = TvStateStore(database_path, clock=lambda: NOW)
    held = store.acquire_lease("healthy-owner", "private-owner-token")

    def rejected_run(_index: int):
        return execute_tv_sync(
            collector=type(
                "ForbiddenCollector",
                (),
                {"collect": lambda self: (_ for _ in ()).throw(AssertionError("collect"))},
            )(),
            planner=lambda collected: collected,
            executor=FakeExecutor(),
            state_store=store,
            policy=__import__(
                "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
            ).TvSyncPolicy(enabled=True, apply_enabled=True),
            apply_requested=True,
            report_dir=tmp_path / "reports",
            now=NOW,
        )

    with ThreadPoolExecutor(max_workers=2) as pool:
        results = tuple(pool.map(rejected_run, range(2)))

    assert all(result.exit_code == 3 for result in results)
    assert results[0].json_path != results[1].json_path
    assert results[0].markdown_path != results[1].markdown_path
    assert all(result.json_path.exists() for result in results)
    assert all(result.markdown_path.exists() for result in results)
    serialized = "".join(result.json_path.read_text(encoding="utf-8") for result in results)
    assert "healthy-owner" not in serialized
    assert "private-owner-token" not in serialized
    assert store.release_lease(held) is True


def test_execute_tv_sync_releases_lease_when_collection_raises(tmp_path: Path) -> None:
    database_path = tmp_path / "vod-filter.db"
    store = TvStateStore(database_path, clock=lambda: NOW)

    class FailingCollector:
        def collect(self):
            raise RuntimeError("collection failed")

    with pytest.raises(RuntimeError, match="collection failed"):
        execute_tv_sync(
            collector=FailingCollector(),
            planner=lambda collected: collected,
            executor=FakeExecutor(),
            state_store=store,
            policy=__import__(
                "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
            ).TvSyncPolicy(enabled=True, apply_enabled=False),
            apply_requested=False,
            report_dir=tmp_path / "reports",
            now=NOW,
        )

    second = TvStateStore(database_path, clock=lambda: NOW).acquire_lease(
        "second-run", "second-token"
    )
    assert second.owner == "second-run"


def test_tv_run_lease_spans_collection_execution_report_and_run_state(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    events: list[str] = []

    class OrderedStore(FakeStateStore):
        def acquire_lease(self, owner: str, token: str):
            events.append("acquire")
            return SimpleNamespace(owner=owner, token=token)

        def renew_lease(self, lease):
            events.append("renew")
            return lease

        def start_run(self, generation_id: str, lease) -> int:
            events.append("start_run")
            return super().start_run(generation_id, lease)

        def finish_run(self, run_id: int, status: str, lease) -> None:
            events.append("finish_run")
            super().finish_run(run_id, status, lease)

        def release_lease(self, lease) -> bool:
            events.append("release")
            return True

    class OrderedCollector(FakeCollector):
        def collect(self):
            events.append("collect")
            return super().collect()

    class OrderedExecutor(FakeExecutor):
        def execute(self, plan, blockers, apply, adopt, lease_guard=None):
            from src.services.tv_destination_executor import TvDestinationExecutionResult

            events.append("execute")
            assert lease_guard is not None
            lease_guard()
            return TvDestinationExecutionResult(plan, (), ())

    def planner(collected):
        events.append("plan")
        return TvPlan("generation-1", (), MappingProxyType({}), (), True)

    real_writer = sync_tv.write_tv_sync_reports

    def writer(*args, **kwargs):
        events.append("report")
        return real_writer(*args, **kwargs)

    monkeypatch.setattr(sync_tv, "write_tv_sync_reports", writer)
    store = OrderedStore()
    execute_tv_sync(
        collector=OrderedCollector(),
        planner=planner,
        executor=OrderedExecutor(),
        state_store=store,
        policy=__import__(
            "src.services.tv_sync_policy", fromlist=["TvSyncPolicy"]
        ).TvSyncPolicy(enabled=True, apply_enabled=False),
        apply_requested=False,
        report_dir=tmp_path,
        now=NOW,
    )

    assert events[0] == "acquire"
    assert events[-1] == "release"
    assert events.index("collect") < events.index("plan") < events.index("execute")
    assert events.index("execute") < events.index("report") < events.index("finish_run")
    assert events.count("renew") >= 5


def test_main_acquires_lease_before_constructing_any_boundary_client(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    boundary_constructors: list[str] = []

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
    monkeypatch.setattr(sync_tv, "write_heartbeat", lambda *args, **kwargs: None)
    monkeypatch.setattr(
        sync_tv,
        "WatchlistAppClient",
        lambda *args, **kwargs: boundary_constructors.append("backend"),
    )
    monkeypatch.setattr(
        sync_tv,
        "SonarrTvClient",
        lambda *args, **kwargs: boundary_constructors.append("sonarr"),
    )
    monkeypatch.setattr(
        sync_tv,
        "PlexTvClient",
        lambda *args, **kwargs: boundary_constructors.append("plex"),
    )

    exit_code = sync_tv.main(
        ["--apply", "--quiet", "--report-dir", str(tmp_path / "reports")]
    )

    assert exit_code == 3
    assert boundary_constructors == []


def test_mid_run_lease_loss_is_controlled_and_does_not_leave_running_state(
    tmp_path: Path,
) -> None:
    class MutableClock:
        def __init__(self) -> None:
            self.now = NOW

        def __call__(self) -> datetime:
            return self.now

    clock = MutableClock()
    database_path = tmp_path / "vod-filter.db"
    state = TvStateStore(database_path, clock=clock)
    contender = TvStateStore(database_path, clock=clock)

    class ReclaimingPlex:
        def add_watchlist_show(self, identity, title: str) -> bool:
            clock.now = clock.now.replace(minute=clock.now.minute + 21)
            contender.acquire_lease("replacement", "replacement-token")
            return True

    from src.services.tv_destination_executor import TvDestinationExecutor
    from src.services.tv_sync_policy import TvSyncPolicy

    result = execute_tv_sync(
        collector=FakeCollector(),
        planner=lambda collected: TvPlan(
            "generation-1",
            (
                TvDecision(
                    "plex_add",
                    "plex_watchlist",
                    "plex_add",
                    100,
                    1,
                    "safe",
                    tmdb_id=200,
                    imdb_id="tt0000200",
                    title="Example",
                ),
            ),
            MappingProxyType({}),
            (),
            True,
        ),
        executor=TvDestinationExecutor(
            state,
            object(),
            ReclaimingPlex(),
            sonarr_root_folder="/tv",
            sonarr_quality_profile_id=1,
        ),
        state_store=state,
        policy=TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path / "reports",
        now=NOW,
    )

    assert result.exit_code == 4
    assert result.run_state == "recollection_required"
    assert result.recollection_required is True
    assert result.blockers == ("tv_run_lease_lost",)
    assert state.get_runs()[0][2] == "failed"
    assert state.get_actions() == ()
    assert state.get_ownership() == ()
    payload = json.loads(result.json_path.read_text(encoding="utf-8"))
    assert payload["blockers"] == ["tv_run_lease_lost"]
    assert payload["run_state"] == "recollection_required"
    assert payload["actions"][0]["status"] == "uncertain_effect"
    assert payload["execution_errors"] == ["plex_add: uncertain_effect"]
    serialized = result.json_path.read_text(encoding="utf-8")
    assert "replacement" not in serialized
    assert "replacement-token" not in serialized
