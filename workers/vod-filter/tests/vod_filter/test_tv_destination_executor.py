from __future__ import annotations

from types import MappingProxyType

import pytest

from src.models.tv_destination import TvDecision, TvPlan
from src.services.tv_destination_executor import TvDestinationExecutor
from src.services.tv_state_store import TvRunLeaseUnavailable
from src.services.tv_sync_policy import TvSyncPolicy, evaluate_tv_plan
from src.models.tv_sync import TvSnapshot
from datetime import datetime, timezone


class FakeStateStore:
    def __init__(
        self,
        events: list[tuple[str, object]] | None = None,
        *,
        fail_completed_effect: bool = False,
    ) -> None:
        self.actions: list[tuple[str, str]] = []
        self.ownership: list[tuple[str, int, str]] = []
        self.removed_ownership: list[tuple[str, int]] = []
        self.events = events
        self.fail_completed_effect = fail_completed_effect

    def record_action(self, action_id: str, action: str, status: str) -> None:
        self.actions.append((action, status))
        if self.events is not None:
            self.events.append(("audit", (action, status)))

    def record_ownership(self, destination: str, tvdb_id: int, origin: str) -> None:
        self.ownership.append((destination, tvdb_id, origin))
        if self.events is not None:
            self.events.append(("ownership", (destination, tvdb_id, origin)))

    def remove_ownership(self, destination: str, tvdb_id: int) -> None:
        self.removed_ownership.append((destination, tvdb_id))
        if self.events is not None:
            self.events.append(("ownership_removed", (destination, tvdb_id)))

    def record_action_effect(
        self,
        lease,
        action_id: str,
        action: str,
        status: str,
        *,
        ownership: tuple[str, int, str] | None = None,
        remove_ownership: tuple[str, int] | None = None,
    ) -> None:
        if status == "completed" and self.fail_completed_effect:
            raise RuntimeError("injected SQLite failure with private details")
        if ownership is not None:
            self.ownership.append(ownership)
        if remove_ownership is not None:
            self.removed_ownership.append(remove_ownership)
        self.actions.append((action, status))
        if self.events is not None:
            self.events.append(
                ("atomic_state", (action, status, ownership, remove_ownership))
            )


class FakeSonarr:
    def __init__(self) -> None:
        self.calls: list[str] = []

    def lookup_by_tvdb(self, tvdb_id: int):
        self.calls.append("lookup")
        return object()

    def add_series(self, lookup, root_folder: str, quality_profile_id: int):
        self.calls.append("add")
        return type("Series", (), {"series_id": 9})()

    def get_series_by_tvdb(self, tvdb_id: int):
        self.calls.append("get")
        return type("Series", (), {"series_id": 9})()

    def set_series_monitored(self, series, monitored: bool):
        self.calls.append("monitor_series")
        return series

    def set_season_monitored(self, series, season_number: int):
        self.calls.append("monitor_season")
        return series

    def search_episode_ids(self, series_id: int, episode_ids: list[int]) -> None:
        self.calls.append("search")


class FakePlex:
    def __init__(
        self,
        *,
        events: list[tuple[str, object]] | None = None,
        fail_tvdb_ids: set[int] | None = None,
        missing_tvdb_ids: set[int] | None = None,
    ) -> None:
        self.calls: list[tuple[str, int]] = []
        self.add_titles: list[str] = []
        self.events = events
        self.fail_tvdb_ids = fail_tvdb_ids or set()
        self.missing_tvdb_ids = missing_tvdb_ids or set()

    def add_watchlist_show(self, identity, title: str) -> bool:
        self.calls.append(("add", identity.tvdb_id))
        if self.events is not None:
            self.events.append(("remote", ("add", identity.tvdb_id)))
        if identity.tvdb_id in self.fail_tvdb_ids:
            raise RuntimeError("private upstream failure")
        self.add_titles.append(title)
        return True

    def remove_watchlist_show(self, tvdb_id: int, tmdb_id: int | None, imdb_id: str | None) -> bool:
        self.calls.append(("remove", tvdb_id))
        if self.events is not None:
            self.events.append(("remote", ("remove", tvdb_id)))
        if tvdb_id in self.fail_tvdb_ids:
            raise RuntimeError("private upstream failure")
        return tvdb_id not in self.missing_tvdb_ids


def decision(action: str, *, tvdb_id: int = 100, destination: str = "plex_watchlist") -> TvDecision:
    return TvDecision(
        action,
        destination,
        action,
        tvdb_id,
        1,
        "test",
        tmdb_id=200,
        imdb_id="tt0000200",
        title="Exact Show",
    )


def plan_with(*decisions: TvDecision) -> TvPlan:
    return TvPlan("generation-1", decisions, MappingProxyType({}), (), True)


def test_executor_reorders_plex_addition_before_removal() -> None:
    state = FakeStateStore()
    plex = FakePlex()
    result = TvDestinationExecutor(state, FakeSonarr(), plex, sonarr_root_folder="/tv", sonarr_quality_profile_id=1).execute(
        plan_with(decision("plex_remove"), decision("plex_add")), blockers=(), apply=True, adopt=False
    )

    assert state.actions == [("plex_add", "completed"), ("plex_remove", "completed")]
    assert plex.calls == [("add", 100), ("remove", 100)]
    assert plex.add_titles == ["Exact Show"]
    assert result.errors == ()


def test_executor_adoption_only_records_manual_ownership_without_monitoring() -> None:
    state = FakeStateStore()
    sonarr = FakeSonarr()

    result = TvDestinationExecutor(state, sonarr, FakePlex(), sonarr_root_folder="/tv", sonarr_quality_profile_id=1).execute(
        plan_with(decision("sonarr_adoption_candidate", destination="sonarr")), blockers=(), apply=True, adopt=True
    )

    assert result.errors == ()
    assert state.ownership == [("sonarr", 100, "manual")]
    assert sonarr.calls == []


def test_adoption_mode_records_only_candidates_from_a_mixed_plan() -> None:
    events: list[tuple[str, object]] = []
    state = FakeStateStore(events)
    sonarr = FakeSonarr()
    plex = FakePlex(events=events)
    sync_plan = plan_with(
        decision("sonarr_adoption_candidate", tvdb_id=100, destination="sonarr"),
        decision("sonarr_add", tvdb_id=101, destination="sonarr"),
        decision("sonarr_monitor_series", tvdb_id=102, destination="sonarr"),
        decision("sonarr_monitor_season", tvdb_id=103, destination="sonarr"),
        decision("sonarr_search_episodes", tvdb_id=104, destination="sonarr"),
        decision("plex_add", tvdb_id=105),
        decision("plex_remove", tvdb_id=106),
    )

    result = TvDestinationExecutor(
        state,
        sonarr,
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        sync_plan,
        blockers=(),
        apply=True,
        adopt=True,
        lease_guard=lambda: events.append(("lease", "renewed")) or object(),
    )

    assert state.ownership == [("sonarr", 100, "manual")]
    assert state.actions == [("sonarr_adoption_candidate", "completed")]
    assert sonarr.calls == []
    assert plex.calls == []
    assert result.statuses == (
        "completed",
        "skipped_adoption_only",
        "skipped_adoption_only",
        "skipped_adoption_only",
        "skipped_adoption_only",
        "skipped_adoption_only",
        "skipped_adoption_only",
    )
    assert events == [
        ("lease", "renewed"),
        (
            "atomic_state",
            (
                "sonarr_adoption_candidate",
                "completed",
                ("sonarr", 100, "manual"),
                None,
            ),
        ),
    ]


def test_adoption_lease_loss_remains_lease_lost_without_state_effect() -> None:
    state = FakeStateStore()

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        FakePlex(),
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(
            decision("sonarr_adoption_candidate", tvdb_id=100, destination="sonarr")
        ),
        blockers=(),
        apply=True,
        adopt=True,
        lease_guard=lambda: (_ for _ in ()).throw(TvRunLeaseUnavailable("lost")),
    )

    assert state.actions == []
    assert state.ownership == []
    assert result.statuses == ("blocked_lease_lost",)
    assert result.errors == ("sonarr_adoption_candidate: lease_lost",)
    assert result.uncertain_effect is False


def test_executor_renews_before_remote_mutation_and_atomic_state_effect() -> None:
    events: list[tuple[str, object]] = []
    state = FakeStateStore(events)
    plex = FakePlex(events=events)

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(decision("plex_add", tvdb_id=101)),
        blockers=(),
        apply=True,
        adopt=False,
        lease_guard=lambda: events.append(("lease", "renewed")) or object(),
    )

    assert result.statuses == ("completed",)
    assert events == [
        ("lease", "renewed"),
        ("remote", ("add", 101)),
        ("lease", "renewed"),
        (
            "atomic_state",
            (
                "plex_add",
                "completed",
                ("plex_watchlist", 101, "worker"),
                None,
            ),
        ),
    ]


@pytest.mark.parametrize(
    ("action", "expected_boundary_calls"),
    [
        ("plex_add", [("add", 101)]),
        ("plex_remove", [("remove", 101)]),
    ],
)
def test_post_effect_sqlite_failure_is_uncertain_and_stops_remaining_mutations(
    action: str,
    expected_boundary_calls: list[tuple[str, int]],
) -> None:
    state = FakeStateStore(fail_completed_effect=True)
    plex = FakePlex()

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(
            decision(action, tvdb_id=101),
            decision(action, tvdb_id=102),
        ),
        blockers=(),
        apply=True,
        adopt=False,
        lease_guard=lambda: object(),
    )

    assert plex.calls == expected_boundary_calls
    assert state.actions == []
    assert state.ownership == []
    assert state.removed_ownership == []
    assert result.statuses == ("uncertain_effect", "blocked_uncertain_effect")
    assert result.errors == (f"{action}: uncertain_effect",)
    assert result.uncertain_effect is True
    assert result.recollection_required is True


def test_sonarr_post_effect_sqlite_failure_is_uncertain_and_stops_next_mutation() -> None:
    state = FakeStateStore(fail_completed_effect=True)
    sonarr = FakeSonarr()

    result = TvDestinationExecutor(
        state,
        sonarr,
        FakePlex(),
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(
            decision("sonarr_add", tvdb_id=101, destination="sonarr"),
            decision("sonarr_add", tvdb_id=102, destination="sonarr"),
        ),
        blockers=(),
        apply=True,
        adopt=False,
        lease_guard=lambda: object(),
    )

    assert sonarr.calls == ["lookup", "add"]
    assert state.actions == []
    assert state.ownership == []
    assert result.statuses == ("uncertain_effect", "blocked_uncertain_effect")
    assert result.errors == ("sonarr_add: uncertain_effect",)
    assert result.uncertain_effect is True


def test_post_effect_lease_loss_is_uncertain_and_aborts_remaining_actions() -> None:
    state = FakeStateStore()
    plex = FakePlex()
    renewals = 0

    def lease_guard() -> None:
        nonlocal renewals
        renewals += 1
        if renewals == 2:
            raise TvRunLeaseUnavailable("lost")

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(
            decision("plex_add", tvdb_id=101),
            decision("plex_add", tvdb_id=102),
            decision("plex_add", tvdb_id=103),
        ),
        blockers=(),
        apply=True,
        adopt=False,
        lease_guard=lease_guard,
    )

    assert plex.calls == [("add", 101)]
    assert state.actions == []
    assert result.statuses == (
        "uncertain_effect",
        "blocked_uncertain_effect",
        "blocked_uncertain_effect",
    )
    assert result.errors == ("plex_add: uncertain_effect",)
    assert result.uncertain_effect is True


def test_pre_effect_lease_loss_blocks_without_calling_the_boundary() -> None:
    plex = FakePlex()

    result = TvDestinationExecutor(
        FakeStateStore(),
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(decision("plex_add", tvdb_id=101)),
        blockers=(),
        apply=True,
        adopt=False,
        lease_guard=lambda: (_ for _ in ()).throw(TvRunLeaseUnavailable("lost")),
    )

    assert plex.calls == []
    assert result.statuses == ("blocked_lease_lost",)
    assert result.errors == ("plex_add: lease_lost",)
    assert result.uncertain_effect is False


def test_executor_blocks_all_mutation_and_records_no_audit_when_policy_blocks() -> None:
    state = FakeStateStore()
    plex = FakePlex()

    result = TvDestinationExecutor(state, FakeSonarr(), plex, sonarr_root_folder="/tv", sonarr_quality_profile_id=1).execute(
        plan_with(decision("plex_add")), blockers=("tv_snapshot_stale",), apply=True, adopt=False
    )

    assert result.errors == ()
    assert state.actions == []
    assert plex.calls == []


def test_invalid_sonarr_identity_blocks_a_valid_plex_action_before_any_execution() -> None:
    state = FakeStateStore()
    sonarr = FakeSonarr()
    plex = FakePlex()
    sync_plan = plan_with(
        decision("plex_add"),
        decision("sonarr_monitor_series", tvdb_id=0, destination="sonarr"),
    )
    snapshot = TvSnapshot(
        "3",
        "generation-1",
        datetime(2026, 7, 26, 12, tzinfo=timezone.utc),
        datetime(2026, 7, 26, 12, tzinfo=timezone.utc),
        "scheduled_full",
        True,
        (),
    )

    blockers = evaluate_tv_plan(
        sync_plan,
        TvSyncPolicy(enabled=True, apply_enabled=True),
        snapshot=snapshot,
        apply_requested=True,
        now=snapshot.published_at,
    )
    result = TvDestinationExecutor(
        state, sonarr, plex, sonarr_root_folder="/tv", sonarr_quality_profile_id=1
    ).execute(sync_plan, blockers=blockers, apply=True, adopt=False)

    assert blockers == ["tv_action_identity_invalid"]
    assert result.errors == ()
    assert state.actions == []
    assert sonarr.calls == []
    assert plex.calls == []


def test_executor_never_exposes_sonarr_delete_action() -> None:
    executor = TvDestinationExecutor(FakeStateStore(), FakeSonarr(), FakePlex(), sonarr_root_folder="/tv", sonarr_quality_profile_id=1)

    assert "delete" not in executor.executable_actions


def test_executor_batches_more_than_fifty_plex_changes_add_first_and_by_tvdb() -> None:
    state = FakeStateStore()
    plex = FakePlex()
    decisions = tuple(
        [decision("plex_remove", tvdb_id=value) for value in range(30, 0, -1)]
        + [decision("plex_add", tvdb_id=value) for value in range(130, 100, -1)]
    )

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(plan_with(*decisions), blockers=(), apply=True, adopt=False)

    assert plex.calls == [
        *[("add", value) for value in range(101, 131)],
        *[("remove", value) for value in range(1, 21)],
    ]
    assert result.attempted_plex_mutations == 50
    assert result.successful_plex_mutations == 50
    assert result.deferred_plex_mutations == 10
    assert result.recollection_required is True
    assert result.statuses.count("deferred_recollection_required") == 10


def test_executor_caps_a_removal_only_batch_at_twenty_five() -> None:
    plex = FakePlex()
    decisions = tuple(
        decision("plex_remove", tvdb_id=value) for value in range(40, 0, -1)
    )

    result = TvDestinationExecutor(
        FakeStateStore(),
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(plan_with(*decisions), blockers=(), apply=True, adopt=False)

    assert plex.calls == [("remove", value) for value in range(1, 26)]
    assert result.attempted_plex_mutations == 25
    assert result.deferred_plex_mutations == 15


def test_executor_persists_each_success_before_the_next_remote_action() -> None:
    events: list[tuple[str, object]] = []
    state = FakeStateStore(events)
    plex = FakePlex(events=events)

    TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(decision("plex_add", tvdb_id=101), decision("plex_add", tvdb_id=102)),
        blockers=(),
        apply=True,
        adopt=False,
    )

    assert events == [
        ("remote", ("add", 101)),
        (
            "atomic_state",
            ("plex_add", "completed", ("plex_watchlist", 101, "worker"), None),
        ),
        ("remote", ("add", 102)),
        (
            "atomic_state",
            ("plex_add", "completed", ("plex_watchlist", 102, "worker"), None),
        ),
    ]


def test_executor_records_partial_failure_without_claiming_success_and_continues() -> None:
    state = FakeStateStore()
    plex = FakePlex(fail_tvdb_ids={101})

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(
        plan_with(decision("plex_add", tvdb_id=101), decision("plex_add", tvdb_id=102)),
        blockers=(),
        apply=True,
        adopt=False,
    )

    assert plex.calls == [("add", 101), ("add", 102)]
    assert state.actions == [("plex_add", "failed"), ("plex_add", "completed")]
    assert state.ownership == [("plex_watchlist", 102, "worker")]
    assert result.statuses == ("error", "completed")
    assert result.successful_plex_mutations == 1
    assert result.recollection_required is True


def test_executor_does_not_claim_a_raced_missing_remove_as_success() -> None:
    state = FakeStateStore()
    plex = FakePlex(missing_tvdb_ids={100})

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(plan_with(decision("plex_remove")), blockers=(), apply=True, adopt=False)

    assert result.statuses == ("error",)
    assert state.actions == [("plex_remove", "failed")]
    assert state.removed_ownership == []


def test_successful_plex_remove_clears_stale_worker_ownership_immediately() -> None:
    state = FakeStateStore()

    result = TvDestinationExecutor(
        state,
        FakeSonarr(),
        FakePlex(),
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    ).execute(plan_with(decision("plex_remove")), blockers=(), apply=True, adopt=False)

    assert result.statuses == ("completed",)
    assert state.removed_ownership == [("plex_watchlist", 100)]
