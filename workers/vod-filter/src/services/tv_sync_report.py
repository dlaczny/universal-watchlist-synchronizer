"""Redacted local reports for an isolated TV destination run."""

from __future__ import annotations

import json
import secrets
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

from src.services.tv_destination_executor import (
    TvDestinationExecutionResult,
    TvDestinationExecutor,
)


@dataclass(frozen=True)
class TvSyncReportPaths:
    json_path: Path
    markdown_path: Path


def write_tv_sync_reports(
    execution: TvDestinationExecutionResult,
    *,
    blockers: tuple[str, ...] | list[str],
    report_dir: Path,
    run_id: int,
    mode: str,
    written_at: datetime | None = None,
    run_state: str = "report_only_pending",
    converged: bool = False,
    final_report_required: bool = False,
) -> TvSyncReportPaths:
    """Write only stable identifiers, outcomes, and reasons -- never boundary payloads."""
    if mode not in {"report_only", "apply"}:
        raise ValueError("TV report mode is invalid")
    if run_state not in {
        "blocked",
        "lease_lost",
        "partial_failure",
        "recollection_required",
        "final_report_required",
        "report_only_pending",
        "converged",
    }:
        raise ValueError("TV report run state is invalid")
    if converged and (mode != "report_only" or run_state != "converged"):
        raise ValueError("TV convergence requires a final report-only run")
    if converged and any(
        decision.action not in {"keep", "skip", "preserve"}
        for decision in execution.plan.decisions
    ):
        raise ValueError("TV convergence report contains a pending mutation")
    if converged and any(
        status not in {"dry_run", "skipped"} for status in execution.statuses
    ):
        raise ValueError("TV convergence report contains a nonfinal execution status")
    timestamp = written_at or datetime.now(timezone.utc)
    report_dir.mkdir(parents=True, exist_ok=True)
    report_id = (
        f"{run_id}-{timestamp.strftime('%Y%m%dT%H%M%S%fZ')}-"
        f"{secrets.token_hex(16)}"
    )
    stem = f"tv-sync-{report_id}"
    rows = [
        {
            "action_id": decision.action_id,
            "destination": decision.destination,
            "action": decision.action,
            "tvdb_id": decision.tvdb_id,
            "tmdb_id": decision.tmdb_id,
            "imdb_id": decision.imdb_id,
            "selected_season_number": decision.selected_season_number,
            "selected_season_availability": decision.selected_season_availability,
            "identity_outcome": decision.identity_outcome,
            "plex_library_present": decision.plex_library_present,
            "scrob_watchlist": decision.scrob_watchlist,
            "scrob_next_up": decision.scrob_next_up,
            "plex_watchlist_present": decision.plex_watchlist_present,
            "any_regular_season_availability": decision.any_regular_season_availability,
            "reason": decision.reason,
            "status": status,
        }
        for decision, status in zip(execution.plan.decisions, execution.statuses, strict=True)
    ]
    payload = {
        "workflow": "tv_sync",
        "report_id": report_id,
        "written_at": timestamp.isoformat(),
        "run_id": run_id,
        "generation_id": execution.plan.generation_id,
        "mode": mode,
        "run_state": run_state,
        "converged": converged,
        "recollection_required": execution.recollection_required,
        "final_report_required": final_report_required,
        "blockers": sorted(blockers),
        "collection_errors": sorted(execution.plan.collection_errors),
        "execution_errors": _redacted_execution_errors(execution),
        "action_counts": _counts(rows, "status"),
        "execution_status_counts": _counts(rows, "status"),
        "planned_action_counts": _counts(rows, "action"),
        "reason_counts": _counts(rows, "reason"),
        "plex_batch": {
            "max_mutations": TvDestinationExecutor.max_plex_mutations,
            "max_removals": TvDestinationExecutor.max_plex_removals,
            "attempted": execution.attempted_plex_mutations,
            "successful": execution.successful_plex_mutations,
            "deferred": execution.deferred_plex_mutations,
        },
        "actions": rows,
    }
    json_path = report_dir / f"{stem}.json"
    markdown_path = report_dir / f"{stem}.md"
    _atomic_write(json_path, json.dumps(payload, indent=2, sort_keys=True) + "\n")
    _atomic_write(markdown_path, _markdown(payload))
    return TvSyncReportPaths(json_path, markdown_path)


def _atomic_write(path: Path, content: str) -> None:
    temp_path = path.with_name(f"{path.name}.tmp-{secrets.token_hex(8)}")
    try:
        temp_path.write_text(content, encoding="utf-8")
        temp_path.replace(path)
    finally:
        temp_path.unlink(missing_ok=True)


def _counts(rows: list[dict[str, object]], key: str) -> dict[str, int]:
    counts: dict[str, int] = {}
    for row in rows:
        value = str(row[key])
        counts[value] = counts.get(value, 0) + 1
    return dict(sorted(counts.items()))


def _redacted_execution_errors(
    execution: TvDestinationExecutionResult,
) -> list[str]:
    permitted = {
        f"{decision.action_id}: {code}"
        for decision in execution.plan.decisions
        for code in {
            "failed",
            "lease_lost",
            "state_persistence_failed",
            "uncertain_effect",
        }
    }
    return sorted(
        error if error in permitted else "execution_error_redacted"
        for error in execution.errors
    )


def _markdown(payload: dict[str, object]) -> str:
    lines = [
        "# TV synchronization report",
        "",
        f"- Report ID: {payload['report_id']}",
        f"- Run: {payload['run_id']}",
        f"- Generation: {payload['generation_id']}",
        f"- Mode: {payload['mode']}",
        f"- Run state: {payload['run_state']}",
        f"- Converged: {str(payload['converged']).lower()}",
        f"- Recollection required: {str(payload['recollection_required']).lower()}",
        f"- Blockers: {', '.join(payload['blockers']) or 'none'}",
        "",
        "## Counts",
        "",
        f"- Planned actions: {_format_counts(payload['planned_action_counts'])}",
        f"- Reasons: {_format_counts(payload['reason_counts'])}",
        f"- Execution statuses: {_format_counts(payload['execution_status_counts'])}",
        "",
        "## Execution errors",
        "",
        *(
            [f"- {error}" for error in payload["execution_errors"]]
            if payload["execution_errors"]
            else ["- none"]
        ),
        "",
        "## Actions",
        "",
        "| Destination | Action | TVDB | Identity outcome | L | W | C | Current exact Plex | Any availability | Season | Selected availability | Status | Reason |",
        "| --- | --- | ---: | --- | --- | --- | --- | --- | --- | ---: | --- | --- | --- |",
    ]
    for row in payload["actions"]:  # type: ignore[index]
        lines.append(
            "| {destination} | {action} | {tvdb_id} | {identity_outcome} | {plex_library_present} | {scrob_watchlist} | {scrob_next_up} | {plex_watchlist_present} | {any_regular_season_availability} | {selected_season_number} | {selected_season_availability} | {status} | {reason} |".format(**row)
        )
    return "\n".join(lines) + "\n"


def _format_counts(value: object) -> str:
    if not isinstance(value, dict) or not value:
        return "none"
    return ", ".join(f"{key}={count}" for key, count in sorted(value.items()))
