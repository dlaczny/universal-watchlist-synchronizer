"""Single-run composition root for report-first reversible TV synchronization."""

from __future__ import annotations

import argparse
import os
import secrets
import sys
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from types import MappingProxyType
from typing import Callable

from dotenv import load_dotenv

sys.path.insert(0, str(Path(__file__).parent))

from healthcheck import write_heartbeat
from src.clients.plex_tv_client import PlexTvClient
from src.clients.sonarr_tv_client import SonarrTvClient
from src.clients.watchlist_app_client import WatchlistAppClient
from src.config import ConfigurationError, load_config
from src.models.tv_destination import TvPlan
from src.services.tv_destination_executor import (
    TvDestinationExecutionResult,
    TvDestinationExecutor,
)
from src.services.tv_state_store import TvRunLeaseUnavailable, TvStateStore
from src.services.tv_sync_collector import TvSyncCollector
from src.services.tv_sync_planner import build_tv_plan
from src.services.tv_sync_policy import TvSyncPolicy, evaluate_tv_plan, report_only_blockers
from src.services.tv_sync_report import write_tv_sync_reports
from src.utils.logging import setup_logging


@dataclass(frozen=True)
class TvSyncRunResult:
    exit_code: int
    blockers: tuple[str, ...]
    json_path: Path
    markdown_path: Path
    run_state: str
    recollection_required: bool
    final_report_required: bool
    converged: bool


def execute_tv_sync(
    *,
    collector=None,
    planner,
    executor=None,
    state_store,
    policy: TvSyncPolicy,
    apply_requested: bool,
    report_dir: Path,
    now: datetime | None = None,
    dependency_factory: Callable[[], tuple[object, object]] | None = None,
) -> TvSyncRunResult:
    """Collect, plan, gate, execute, report, and persist one isolated TV run."""
    owner = f"tv-sync-{os.getpid()}-{secrets.token_hex(8)}"
    token = secrets.token_hex(32)
    try:
        lease = state_store.acquire_lease(owner, token)
    except TvRunLeaseUnavailable:
        return _lease_unavailable_result(
            report_dir=report_dir,
            apply_requested=apply_requested,
            written_at=now,
        )

    run_id: int | None = None
    run_finished = False
    plan: TvPlan | None = None
    execution: TvDestinationExecutionResult | None = None

    def renew_lease():
        nonlocal lease
        lease = state_store.renew_lease(lease)
        return lease

    try:
        if dependency_factory is not None:
            if collector is not None or executor is not None:
                raise ValueError("TV dependency factory cannot be combined with dependencies")
            collector, executor = dependency_factory()
        if collector is None or executor is None:
            raise ValueError("TV collector and executor are required")
        collected = collector.collect()
        renew_lease()
        plan = planner(collected)
        generation_id = plan.generation_id or "unavailable"
        renew_lease()
        run_id = state_store.start_run(generation_id, lease)
        blockers = evaluate_tv_plan(
            plan,
            policy,
            snapshot=collected.snapshot,
            apply_requested=apply_requested,
            now=now,
        )
        apply = apply_requested and policy.enabled and policy.apply_enabled
        renew_lease()
        execution = executor.execute(
            plan,
            blockers,
            apply=apply,
            adopt=apply and policy.adoption_enabled,
            lease_guard=renew_lease,
        )
        if any(error.endswith(": lease_lost") for error in execution.errors):
            raise TvRunLeaseUnavailable("TV run lease was lost")
        renew_lease()
        effective_blockers = tuple(blockers) if apply_requested else report_only_blockers(blockers)
        final_actions = {"keep", "skip", "preserve"}
        final_report_required = apply and not effective_blockers
        if execution.uncertain_effect:
            run_state = "recollection_required"
            exit_code = 4
        elif execution.errors:
            run_state = "partial_failure"
            exit_code = 2
        elif effective_blockers:
            run_state = "blocked"
            exit_code = 3
        elif apply and execution.recollection_required:
            run_state = "recollection_required"
            exit_code = 4
        elif apply:
            run_state = "final_report_required"
            exit_code = 4
        elif all(decision.action in final_actions for decision in plan.decisions):
            run_state = "converged"
            exit_code = 0
        else:
            run_state = "report_only_pending"
            exit_code = 0
        converged = run_state == "converged"
        paths = write_tv_sync_reports(
            execution,
            blockers=blockers,
            report_dir=report_dir,
            run_id=run_id,
            mode="apply" if apply else "report_only",
            run_state=run_state,
            converged=converged,
            final_report_required=final_report_required,
        )
        renew_lease()
        state_store.finish_run(
            run_id,
            "completed" if exit_code in {0, 4} else "failed",
            lease,
        )
        run_finished = True
        return TvSyncRunResult(
            exit_code,
            tuple(blockers),
            paths.json_path,
            paths.markdown_path,
            run_state,
            execution.recollection_required,
            final_report_required,
            converged,
        )
    except TvRunLeaseUnavailable:
        if run_id is not None and not run_finished:
            state_store.mark_run_lease_lost(run_id, lease)
            run_finished = True
        return _lease_lost_result(
            report_dir=report_dir,
            apply_requested=apply_requested,
            run_id=run_id or 0,
            plan=plan,
            execution=execution,
            written_at=now,
        )
    except Exception:
        if run_id is not None and not run_finished:
            try:
                renew_lease()
                state_store.finish_run(run_id, "failed", lease)
                run_finished = True
            except TvRunLeaseUnavailable:
                state_store.mark_run_lease_lost(run_id, lease)
                run_finished = True
                return _lease_lost_result(
                    report_dir=report_dir,
                    apply_requested=apply_requested,
                    run_id=run_id,
                    plan=plan,
                    execution=execution,
                    written_at=now,
                )
        raise
    finally:
        try:
            state_store.release_lease(lease)
        except Exception:
            # Never hide the controlled outcome or the original run failure.
            pass


def _lease_unavailable_result(
    *,
    report_dir: Path,
    apply_requested: bool,
    written_at: datetime | None,
) -> TvSyncRunResult:
    blocker = "tv_run_lease_unavailable"
    plan = TvPlan(None, (), MappingProxyType({}), (), False)
    execution = TvDestinationExecutionResult(plan, (), ())
    paths = write_tv_sync_reports(
        execution,
        blockers=(blocker,),
        report_dir=report_dir,
        run_id=0,
        mode="apply" if apply_requested else "report_only",
        written_at=written_at,
        run_state="blocked",
    )
    return TvSyncRunResult(
        3,
        (blocker,),
        paths.json_path,
        paths.markdown_path,
        "blocked",
        False,
        False,
        False,
    )


def _lease_lost_result(
    *,
    report_dir: Path,
    apply_requested: bool,
    run_id: int,
    plan: TvPlan | None,
    execution: TvDestinationExecutionResult | None,
    written_at: datetime | None,
) -> TvSyncRunResult:
    blocker = "tv_run_lease_lost"
    if plan is None:
        plan = TvPlan(None, (), MappingProxyType({}), (), False)
    if execution is None:
        execution = TvDestinationExecutionResult(
            plan,
            tuple("blocked_lease_lost" for _ in plan.decisions),
            (),
        )
    uncertain_effect = execution.uncertain_effect
    run_state = "recollection_required" if uncertain_effect else "lease_lost"
    paths = write_tv_sync_reports(
        execution,
        blockers=(blocker,),
        report_dir=report_dir,
        run_id=run_id,
        mode="apply" if apply_requested else "report_only",
        written_at=written_at,
        run_state=run_state,
        final_report_required=uncertain_effect,
    )
    return TvSyncRunResult(
        4 if uncertain_effect else 3,
        (blocker,),
        paths.json_path,
        paths.markdown_path,
        run_state,
        uncertain_effect,
        uncertain_effect,
        False,
    )


def parse_args(argv=None):
    parser = argparse.ArgumentParser(
        description="Plan and apply reversible TV destination synchronization"
    )
    parser.add_argument(
        "--apply",
        action="store_true",
        help="Apply only when the host TV apply gate is also enabled",
    )
    parser.add_argument("--report-dir", default="data/reports")
    parser.add_argument("--quiet", action="store_true")
    parser.add_argument("--once", action="store_true", help="Run once (the TV CLI is always single-run)")
    return parser.parse_args(argv)


def build_tv_sync_policy(config) -> TvSyncPolicy:
    return TvSyncPolicy(
        enabled=config.tv_sync_enabled,
        apply_enabled=config.tv_sync_apply,
        adoption_enabled=config.tv_sync_adopt_existing_destinations,
        history_apply_enabled=config.trakt_history_sync_apply,
        plex_library_mutation_enabled=False,
        season_file_deletion_enabled=config.tv_sync_allow_season_file_deletion,
        terminal_series_deletion_enabled=config.tv_sync_allow_terminal_series_deletion,
        no_recycle_bin_delete_enabled=config.tv_sync_allow_no_recycle_bin_delete,
        max_snapshot_age_minutes=config.tv_sync_max_snapshot_age_minutes,
    )


def main(argv=None) -> int:
    load_dotenv()
    args = parse_args(argv)
    setup_logging(
        log_level="WARNING" if args.quiet else os.getenv("LOG_LEVEL", "INFO").upper(),
        log_format="human",
    )
    try:
        config = load_config()
        config.validate()
        if config.watchlist_source != "watchlist_app":
            raise ConfigurationError("sync_tv.py requires WATCHLIST_SOURCE=watchlist_app")
        if not config.tv_sync_enabled:
            raise ConfigurationError("TV_SYNC_ENABLED=true is required for sync_tv.py")
        state_store = TvStateStore(config.database_path)

        def dependency_factory() -> tuple[object, object]:
            backend = WatchlistAppClient(
                config.watchlist_app_url,
                timeout_seconds=config.watchlist_app_timeout_seconds,
                sync_timeout_seconds=config.watchlist_app_sync_timeout_seconds,
                sync_key=config.watchlist_app_sync_key,
            )
            sonarr = SonarrTvClient(config.sonarr_url, config.sonarr_api_key)
            plex = PlexTvClient(config.plex_url, config.plex_token)
            collector = TvSyncCollector(
                backend_client=backend,
                sonarr_client=sonarr,
                plex_client=plex,
                state_store=state_store,
                plex_library_name=config.plex_tv_library_name,
            )
            executor = TvDestinationExecutor(
                state_store,
                sonarr,
                plex,
                sonarr_root_folder=config.sonarr_root_folder,
                sonarr_quality_profile_id=config.sonarr_quality_profile_id,
            )
            return collector, executor

        result = execute_tv_sync(
            planner=build_tv_plan,
            state_store=state_store,
            policy=build_tv_sync_policy(config),
            apply_requested=args.apply,
            report_dir=Path(args.report_dir),
            dependency_factory=dependency_factory,
        )
    except (ConfigurationError, Exception) as error:
        print(f"TV sync failed: {error}", file=sys.stderr)
        return 1
    heartbeat_status = {
        0: "completed" if result.converged else "reconciliation",
        2: "partial",
        3: "blocked",
        4: "reconciliation",
    }.get(result.exit_code, "failed")
    if "tv_run_lease_unavailable" not in result.blockers:
        write_heartbeat(
            config.database_path.parent / "last-run.json",
            status=heartbeat_status,
            exit_code=result.exit_code,
            workflow="tv_sync",
        )
    if not args.quiet:
        print(f"TV sync JSON report: {result.json_path}")
        print(f"TV sync Markdown report: {result.markdown_path}")
    return result.exit_code


if __name__ == "__main__":
    raise SystemExit(main())
