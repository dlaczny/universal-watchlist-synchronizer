"""Stateful boundary simulation for the reversible TV workflow."""

from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path

from src.clients.plex_tv_client import PlexTvShow, VerifiedTvIdentity
from src.clients.sonarr_tv_client import SonarrSeries
from src.models.tv_destination import TvCollectedState, TvOwnership
from src.models.tv_sync import TvAvailability, TvEpisode, TvSeason, TvShow, TvSnapshot
from src.services.tv_destination_executor import TvDestinationExecutor
from src.services.tv_sync_planner import build_tv_plan
from src.services.tv_sync_policy import TvSyncPolicy, evaluate_tv_plan
from sync_tv import execute_tv_sync


NOW = datetime(2026, 7, 26, 12, tzinfo=timezone.utc)
TVDB_ID = 7101


class StateStore:
    def __init__(self) -> None:
        self.actions: list[tuple[str, str]] = []
        self.ownership: list[TvOwnership] = []
        self.runs: list[tuple[int, str]] = []
        self.lease = None

    def acquire_lease(self, owner: str, token: str):
        assert self.lease is None
        self.lease = (owner, token)
        return self.lease

    def renew_lease(self, lease):
        assert lease == self.lease
        return lease

    def release_lease(self, lease) -> bool:
        assert lease == self.lease
        self.lease = None
        return True

    def record_action(self, action_id: str, action: str, status: str) -> None:
        self.actions.append((action, status))

    def record_ownership(self, destination: str, tvdb_id: int, origin: str) -> None:
        self.ownership.append(TvOwnership(destination, tvdb_id, origin))

    def remove_ownership(self, destination: str, tvdb_id: int) -> None:
        self.ownership = [
            item
            for item in self.ownership
            if (item.destination, item.tvdb_id) != (destination, tvdb_id)
        ]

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
        if ownership is not None:
            self.record_ownership(*ownership)
        if remove_ownership is not None:
            self.remove_ownership(*remove_ownership)
        self.record_action(action_id, action, status)

    def start_run(self, generation_id: str, lease) -> int:
        assert lease == self.lease
        run_id = len(self.runs) + 1
        self.runs.append((run_id, "running"))
        return run_id

    def finish_run(self, run_id: int, status: str, lease) -> None:
        assert lease == self.lease
        self.runs[run_id - 1] = (run_id, status)

    def mark_run_lease_lost(self, run_id: int, lease) -> bool:
        self.runs[run_id - 1] = (run_id, "failed")
        return True


class Sonarr:
    def __init__(self, series: SonarrSeries | None = None) -> None:
        self.series = series
        self.calls: list[str] = []

    def lookup_by_tvdb(self, tvdb_id: int):
        assert tvdb_id == TVDB_ID
        self.calls.append("lookup")
        return object()

    def add_series(self, lookup, root_folder: str, quality_profile_id: int):
        assert root_folder == "/tv"
        assert quality_profile_id == 1
        self.calls.append("add")
        self.series = SonarrSeries(17, TVDB_ID, "Example", True, {1: True}, {"id": 17, "tvdbId": TVDB_ID})
        return self.series

    def get_series_by_tvdb(self, tvdb_id: int):
        assert tvdb_id == TVDB_ID
        return self.series

    def set_series_monitored(self, series, monitored: bool):
        self.calls.append("monitor_series")
        return series

    def set_season_monitored(self, series, season_number: int):
        self.calls.append(f"monitor_season:{season_number}")
        return series

    def search_episode_ids(self, series_id: int, episode_ids: list[int]) -> None:
        self.calls.append(f"search:{series_id}:{episode_ids}")


class Plex:
    def __init__(self) -> None:
        self.watchlist: set[int] = set()
        self.calls: list[str] = []

    def add_watchlist_show(self, identity: VerifiedTvIdentity, title: str) -> bool:
        assert title == "Example"
        self.watchlist.add(identity.tvdb_id)
        self.calls.append("add")
        return True

    def remove_watchlist_show(self, tvdb_id: int, tmdb_id: int | None, imdb_id: str | None) -> bool:
        self.watchlist.discard(tvdb_id)
        self.calls.append("remove")
        return True


def show(*, first: str, second: str | None = None, season_one_watched: bool = False) -> TvShow:
    def season(number: int, availability: str, watched: bool) -> TvSeason:
        return TvSeason(
            number,
            TvAvailability(availability, "PL", NOW),
            (
                TvEpisode(
                    number * 100,
                    number,
                    1,
                    number * 1000,
                    NOW,
                    watched,
                    NOW if watched else None,
                ),
            ),
        )

    seasons = [season(1, first, season_one_watched)]
    if second:
        seasons.append(season(2, second, False))
    states = [value.availability.state for value in seasons]
    aggregate = (
        "available"
        if "available" in states
        else "confirmed_unavailable"
        if all(value == "confirmed_unavailable" for value in states)
        else "uncertain"
    )
    return TvShow(
        9001,
        TVDB_ID,
        "Example",
        TvAvailability("unknown", "PL", NOW),
        tuple(seasons),
        next_episode_season=2 if second and season_one_watched else None,
        imdb_id="tt0009001",
        scrob_next_up=bool(second and season_one_watched),
        any_regular_season_availability=aggregate,
    )


def collected(
    show_value: TvShow,
    *,
    sonarr: SonarrSeries | None = None,
    plex_existing: bool = False,
    library: bool = False,
    ownership: tuple[TvOwnership, ...] = (),
    episode_mappings: tuple[tuple[int, int, int, int], ...] = (),
) -> TvCollectedState:
    identity = VerifiedTvIdentity(TVDB_ID, 9001, "tt0009001")
    return TvCollectedState(
        TvSnapshot("3", "generation-1", NOW, NOW, "scheduled_full", True, (show_value,)),
        (sonarr,) if sonarr else (),
        episode_mappings,
        (PlexTvShow("plex-7101", identity),) if plex_existing else (),
        frozenset({identity}) if library else frozenset(),
        ownership,
        (),
    )


def apply(plan, state: StateStore, sonarr: Sonarr, plex: Plex, *, adopt: bool = False):
    snapshot = TvSnapshot("3", "generation-1", NOW, NOW, "scheduled_full", True, ())
    blockers = evaluate_tv_plan(
        plan,
        TvSyncPolicy(enabled=True, apply_enabled=True, adoption_enabled=adopt),
        snapshot=snapshot,
        apply_requested=True,
        now=NOW,
    )
    result = TvDestinationExecutor(
        state, sonarr, plex, sonarr_root_folder="/tv", sonarr_quality_profile_id=1
    ).execute(plan, blockers, apply=True, adopt=adopt)
    return blockers, result


def test_unavailable_season_adds_monitors_and_library_presence_adds_plex_watchlist() -> None:
    state, sonarr, plex = StateStore(), Sonarr(), Plex()
    plan = build_tv_plan(
        collected(
            show(first="confirmed_unavailable"),
            library=True,
            episode_mappings=((TVDB_ID, 1, 1, 97001),),
        )
    )

    blockers, result = apply(plan, state, sonarr, plex)

    assert blockers == []
    assert result.errors == ()
    assert sonarr.calls == ["lookup", "add", "monitor_season:1", "search:17:[97001]"]
    assert plex.watchlist == {TVDB_ID}
    assert {(item.destination, item.origin) for item in state.ownership} == {
        ("sonarr", "worker"),
        ("plex_watchlist", "worker"),
    }


def test_provider_available_skips_sonarr_and_completion_advances_to_unavailable_second_season() -> None:
    available = build_tv_plan(collected(show(first="available")))
    advanced = build_tv_plan(collected(show(first="available", second="confirmed_unavailable", season_one_watched=True)))

    assert [
        (decision.action, decision.reason)
        for decision in available.decisions_for("sonarr")
    ] == [("skip", "selected_season_available_no_sonarr_mutation")]
    assert advanced.selected_season_by_tvdb == {TVDB_ID: 2}
    assert {item.action for item in advanced.decisions_for("sonarr")} == {"sonarr_add", "sonarr_monitor_season", "skip"}


def test_no_provider_or_library_removes_exact_plex_row_and_adopts_manual_sonarr_only_when_requested() -> None:
    existing = SonarrSeries(17, TVDB_ID, "Example", True, {1: True}, {"id": 17, "tvdbId": TVDB_ID})
    removal_plan = build_tv_plan(collected(show(first="confirmed_unavailable"), plex_existing=True))
    adoption_plan = build_tv_plan(
        collected(show(first="confirmed_unavailable"), sonarr=existing, library=True)
    )
    state, sonarr, plex = StateStore(), Sonarr(existing), Plex()
    plex.watchlist.add(TVDB_ID)

    removal_blockers, _ = apply(removal_plan, state, sonarr, plex)
    sonarr.calls.clear()
    adoption_blockers, _ = apply(adoption_plan, state, sonarr, plex, adopt=True)

    assert removal_blockers == []
    assert plex.calls == ["remove"]
    assert plex.watchlist == set()
    assert adoption_blockers == []
    assert TvOwnership("sonarr", TVDB_ID, "manual") in state.ownership
    assert sonarr.calls == []
    assert plex.calls == ["remove"]


def test_unknown_provider_is_quarantined_and_second_apply_converges_to_keep_or_skip() -> None:
    unknown_plan = build_tv_plan(collected(show(first="unknown")))
    existing = SonarrSeries(17, TVDB_ID, "Example", True, {1: True}, {"id": 17, "tvdbId": TVDB_ID})
    converged_plan = build_tv_plan(
        collected(
            show(first="available"),
            sonarr=existing,
            plex_existing=True,
            ownership=(TvOwnership("sonarr", TVDB_ID, "worker"), TvOwnership("plex_watchlist", TVDB_ID, "worker")),
        )
    )
    state, sonarr, plex = StateStore(), Sonarr(), Plex()

    blockers, unknown_result = apply(unknown_plan, state, sonarr, plex)
    convergence_blockers, convergence_result = apply(converged_plan, state, sonarr, plex)

    assert blockers == []
    assert unknown_result.statuses == tuple("skipped" for _ in unknown_plan.decisions)
    assert sonarr.calls == [] and plex.calls == []
    assert convergence_blockers == []
    assert convergence_result.errors == ()
    assert {item.action for item in converged_plan.decisions} <= {"keep", "skip"}


class LiveCollector:
    def __init__(self, plex: Plex, state: StateStore) -> None:
        self.plex = plex
        self.state = state
        self.collect_count = 0

    def collect(self) -> TvCollectedState:
        self.collect_count += 1
        return collected(
            show(first="available"),
            plex_existing=TVDB_ID in self.plex.watchlist,
            ownership=tuple(self.state.ownership),
        )


def test_apply_stops_after_one_batch_and_final_convergence_recollects_report_only(
    tmp_path: Path,
) -> None:
    state, sonarr, plex = StateStore(), Sonarr(), Plex()
    collector = LiveCollector(plex, state)
    executor = TvDestinationExecutor(
        state,
        sonarr,
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    )

    applied = execute_tv_sync(
        collector=collector,
        planner=build_tv_plan,
        executor=executor,
        state_store=state,
        policy=TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path,
        now=NOW,
    )

    assert applied.exit_code == 4
    assert applied.run_state == "recollection_required"
    assert applied.recollection_required is True
    assert applied.converged is False
    assert collector.collect_count == 1
    assert plex.watchlist == {TVDB_ID}

    final = execute_tv_sync(
        collector=collector,
        planner=build_tv_plan,
        executor=executor,
        state_store=state,
        policy=TvSyncPolicy(enabled=True, apply_enabled=False),
        apply_requested=False,
        report_dir=tmp_path,
        now=NOW,
    )

    assert collector.collect_count == 2
    assert final.exit_code == 0
    assert final.run_state == "converged"
    assert final.recollection_required is False
    assert final.converged is True
    payload = json.loads(final.json_path.read_text(encoding="utf-8"))
    assert payload["mode"] == "report_only"
    assert payload["converged"] is True
    assert {item["action"] for item in payload["actions"]} <= {"keep", "skip", "preserve"}


def test_uncertain_effect_stops_apply_and_next_run_recollects_live_state(
    tmp_path: Path,
) -> None:
    class FailFirstCompletedEffectState(StateStore):
        def __init__(self) -> None:
            super().__init__()
            self.fail_next_completed_effect = True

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
            if status == "completed" and self.fail_next_completed_effect:
                self.fail_next_completed_effect = False
                raise RuntimeError("injected SQLite failure with private details")
            super().record_action_effect(
                lease,
                action_id,
                action,
                status,
                ownership=ownership,
                remove_ownership=remove_ownership,
            )

    state, sonarr, plex = FailFirstCompletedEffectState(), Sonarr(), Plex()
    collector = LiveCollector(plex, state)
    executor = TvDestinationExecutor(
        state,
        sonarr,
        plex,
        sonarr_root_folder="/tv",
        sonarr_quality_profile_id=1,
    )

    uncertain = execute_tv_sync(
        collector=collector,
        planner=build_tv_plan,
        executor=executor,
        state_store=state,
        policy=TvSyncPolicy(enabled=True, apply_enabled=True),
        apply_requested=True,
        report_dir=tmp_path,
        now=NOW,
    )

    assert uncertain.exit_code == 4
    assert uncertain.run_state == "recollection_required"
    assert collector.collect_count == 1
    assert plex.calls == ["add"]
    assert state.ownership == []
    uncertain_payload = json.loads(uncertain.json_path.read_text(encoding="utf-8"))
    assert "uncertain_effect" in uncertain_payload["execution_status_counts"]
    assert uncertain_payload["execution_errors"] == [
        "generation-1:plex_watchlist:7101:0:plex_add: uncertain_effect"
    ]

    recollected = execute_tv_sync(
        collector=collector,
        planner=build_tv_plan,
        executor=executor,
        state_store=state,
        policy=TvSyncPolicy(enabled=True, apply_enabled=False),
        apply_requested=False,
        report_dir=tmp_path,
        now=NOW,
    )

    assert collector.collect_count == 2
    assert plex.calls == ["add"]
    assert recollected.exit_code == 0
    assert recollected.converged is True
