"""Execute only explicitly approved reversible TV destination operations."""

from __future__ import annotations

from dataclasses import dataclass
from typing import Callable

from src.clients.plex_tv_client import VerifiedTvIdentity
from src.models.tv_destination import TvDecision, TvPlan
from src.services.tv_state_store import TvRunLeaseUnavailable


@dataclass(frozen=True)
class TvDestinationExecutionResult:
    plan: TvPlan
    statuses: tuple[str, ...]
    errors: tuple[str, ...]
    attempted_plex_mutations: int = 0
    successful_plex_mutations: int = 0
    deferred_plex_mutations: int = 0
    recollection_required: bool = False
    uncertain_effect: bool = False


class TvDestinationExecutor:
    """Apply a fresh deterministic plan; no delete action exists in this surface."""

    max_plex_mutations = 50
    max_plex_removals = 25

    executable_actions = frozenset(
        {
            "sonarr_add",
            "sonarr_monitor_series",
            "sonarr_monitor_season",
            "sonarr_search_episodes",
            "sonarr_adoption_candidate",
            "plex_add",
            "plex_remove",
        }
    )

    def __init__(
        self,
        state_store,
        sonarr_client,
        plex_client,
        *,
        sonarr_root_folder: str,
        sonarr_quality_profile_id: int,
    ) -> None:
        self.state_store = state_store
        self.sonarr_client = sonarr_client
        self.plex_client = plex_client
        self.sonarr_root_folder = sonarr_root_folder
        self.sonarr_quality_profile_id = sonarr_quality_profile_id
        self._series_by_tvdb: dict[int, object] = {}

    def execute(
        self,
        plan: TvPlan,
        blockers: tuple[str, ...] | list[str],
        apply: bool,
        adopt: bool,
        lease_guard: Callable[[], object] | None = None,
    ) -> TvDestinationExecutionResult:
        if blockers and apply:
            return TvDestinationExecutionResult(plan, tuple("blocked" for _ in plan.decisions), ())
        if not apply:
            return TvDestinationExecutionResult(plan, tuple("dry_run" for _ in plan.decisions), ())

        if adopt:
            statuses = [
                "deferred_recollection_required"
                if decision.action == "sonarr_adoption_candidate"
                else "skipped_adoption_only"
                if decision.action in self.executable_actions
                else "skipped"
                for decision in plan.decisions
            ]
        else:
            statuses = [
                "deferred_recollection_required"
                if decision.action in self.executable_actions
                else "skipped"
                for decision in plan.decisions
            ]
        errors: list[str] = []
        plex_indices = [
            index
            for index, decision in enumerate(plan.decisions)
            if decision.action in {"plex_add", "plex_remove"}
        ]
        if adopt:
            selected_plex_indices: list[int] = []
            execution_indices = [
                index
                for index, decision in enumerate(plan.decisions)
                if decision.action == "sonarr_adoption_candidate"
            ]
        else:
            selected_plex_indices = self._select_plex_batch(plan, plex_indices)
            non_plex_indices = [
                index
                for index, decision in enumerate(plan.decisions)
                if decision.action in self.executable_actions
                and decision.action not in {"plex_add", "plex_remove"}
            ]
            execution_indices = [*non_plex_indices, *selected_plex_indices]
        attempted_plex = 0
        successful_plex = 0
        uncertain_effect = False
        for position, index in enumerate(execution_indices):
            decision = plan.decisions[index]
            if decision.action in {"plex_add", "plex_remove"}:
                attempted_plex += 1
            try:
                status, ownership, removed_ownership = self._execute_decision(
                    decision,
                    adopt=adopt,
                    lease_guard=lease_guard,
                )
            except TvRunLeaseUnavailable:
                self._block_remaining(
                    statuses,
                    execution_indices[position:],
                    "blocked_lease_lost",
                )
                errors.append(f"{decision.action_id}: lease_lost")
                break
            except Exception:
                statuses[index] = "error"
                # Do not place a client exception (which can contain headers or URLs) in reports.
                try:
                    lease = self._renew(lease_guard)
                    self.state_store.record_action_effect(
                        lease,
                        decision.action_id,
                        decision.action,
                        "failed",
                    )
                except TvRunLeaseUnavailable:
                    self._block_remaining(
                        statuses,
                        execution_indices[position:],
                        "blocked_lease_lost",
                    )
                    errors.append(f"{decision.action_id}: lease_lost")
                    break
                except Exception:
                    self._block_remaining(
                        statuses,
                        execution_indices[position + 1 :],
                        "blocked_state_persistence_failed",
                    )
                    errors.append(f"{decision.action_id}: state_persistence_failed")
                    break
                errors.append(f"{decision.action_id}: failed")
                continue

            if status != "completed":
                statuses[index] = status
                continue
            try:
                lease = self._renew(lease_guard)
                self.state_store.record_action_effect(
                    lease,
                    decision.action_id,
                    decision.action,
                    "completed",
                    ownership=ownership,
                    remove_ownership=removed_ownership,
                )
            except TvRunLeaseUnavailable:
                if decision.action == "sonarr_adoption_candidate":
                    statuses[index] = "blocked_lease_lost"
                    self._block_remaining(
                        statuses,
                        execution_indices[position + 1 :],
                        "blocked_lease_lost",
                    )
                    errors.append(f"{decision.action_id}: lease_lost")
                else:
                    statuses[index] = "uncertain_effect"
                    self._block_remaining(
                        statuses,
                        execution_indices[position + 1 :],
                        "blocked_uncertain_effect",
                    )
                    errors.append(f"{decision.action_id}: uncertain_effect")
                    uncertain_effect = True
                break
            except Exception:
                if decision.action == "sonarr_adoption_candidate":
                    statuses[index] = "error"
                    self._block_remaining(
                        statuses,
                        execution_indices[position + 1 :],
                        "blocked_state_persistence_failed",
                    )
                    errors.append(f"{decision.action_id}: state_persistence_failed")
                else:
                    statuses[index] = "uncertain_effect"
                    self._block_remaining(
                        statuses,
                        execution_indices[position + 1 :],
                        "blocked_uncertain_effect",
                    )
                    errors.append(f"{decision.action_id}: uncertain_effect")
                    uncertain_effect = True
                break
            statuses[index] = status
            if decision.action in {"plex_add", "plex_remove"}:
                successful_plex += 1
        return TvDestinationExecutionResult(
            plan,
            tuple(statuses),
            tuple(errors),
            attempted_plex_mutations=attempted_plex,
            successful_plex_mutations=successful_plex,
            deferred_plex_mutations=(
                0 if adopt else len(plex_indices) - len(selected_plex_indices)
            ),
            recollection_required=bool(execution_indices),
            uncertain_effect=uncertain_effect,
        )

    @staticmethod
    def _block_remaining(
        statuses: list[str],
        indices: list[int],
        status: str,
    ) -> None:
        for index in indices:
            statuses[index] = status

    def _select_plex_batch(
        self,
        plan: TvPlan,
        indices: list[int],
    ) -> list[int]:
        ordered = sorted(
            indices,
            key=lambda index: (
                0 if plan.decisions[index].action == "plex_add" else 1,
                plan.decisions[index].tvdb_id is None,
                plan.decisions[index].tvdb_id or 0,
            ),
        )
        selected: list[int] = []
        removal_count = 0
        for index in ordered:
            if len(selected) >= self.max_plex_mutations:
                break
            decision = plan.decisions[index]
            if decision.action == "plex_remove":
                if removal_count >= self.max_plex_removals:
                    continue
                removal_count += 1
            selected.append(index)
        return selected

    def _execute_decision(
        self,
        decision: TvDecision,
        *,
        adopt: bool,
        lease_guard: Callable[[], object] | None,
    ) -> tuple[str, tuple[str, int, str] | None, tuple[str, int] | None]:
        if decision.action in {"keep", "skip", "preserve"}:
            return "skipped", None, None
        tvdb_id = self._tvdb_id(decision)
        if decision.action == "sonarr_adoption_candidate":
            if not adopt:
                return "skipped", None, None
            return "completed", ("sonarr", tvdb_id, "manual"), None
        if decision.action == "sonarr_add":
            lookup = self.sonarr_client.lookup_by_tvdb(tvdb_id)
            self._renew(lease_guard)
            series = self.sonarr_client.add_series(
                lookup, self.sonarr_root_folder, self.sonarr_quality_profile_id
            )
            self._series_by_tvdb[tvdb_id] = series
            return "completed", ("sonarr", tvdb_id, "worker"), None
        if decision.action == "sonarr_monitor_series":
            series = self._series(tvdb_id)
            self._renew(lease_guard)
            self._series_by_tvdb[tvdb_id] = self.sonarr_client.set_series_monitored(
                series,
                monitored=True,
            )
            return "completed", None, None
        if decision.action == "sonarr_monitor_season":
            if decision.selected_season_number is None:
                raise ValueError("selected season is required")
            series = self._series(tvdb_id)
            self._renew(lease_guard)
            self._series_by_tvdb[tvdb_id] = self.sonarr_client.set_season_monitored(
                series, decision.selected_season_number
            )
            return "completed", None, None
        if decision.action == "sonarr_search_episodes":
            series = self._series(tvdb_id)
            self._renew(lease_guard)
            self.sonarr_client.search_episode_ids(
                series.series_id,
                list(decision.episode_numbers),
            )
            return "completed", None, None
        if decision.action == "plex_add":
            self._renew(lease_guard)
            added = self.plex_client.add_watchlist_show(
                VerifiedTvIdentity(tvdb_id, decision.tmdb_id, decision.imdb_id),
                decision.title or "",
            )
            if not added:
                raise RuntimeError("Plex discovery identity was not found")
            return "completed", ("plex_watchlist", tvdb_id, "worker"), None
        if decision.action == "plex_remove":
            self._renew(lease_guard)
            removed = self.plex_client.remove_watchlist_show(
                tvdb_id,
                decision.tmdb_id,
                decision.imdb_id,
            )
            if not removed:
                raise RuntimeError("Plex exact watchlist row changed before removal")
            return "completed", None, ("plex_watchlist", tvdb_id)
        raise RuntimeError("TV action is not executable")

    @staticmethod
    def _renew(lease_guard: Callable[[], object] | None) -> object | None:
        return lease_guard() if lease_guard is not None else None

    def _series(self, tvdb_id: int):
        series = self._series_by_tvdb.get(tvdb_id)
        if series is None:
            series = self.sonarr_client.get_series_by_tvdb(tvdb_id)
        if series is None:
            raise RuntimeError("exact Sonarr series is unavailable")
        return series

    @staticmethod
    def _tvdb_id(decision: TvDecision) -> int:
        value = decision.tvdb_id
        if not isinstance(value, int) or isinstance(value, bool) or value <= 0:
            raise ValueError("positive TVDB identity is required")
        return value
