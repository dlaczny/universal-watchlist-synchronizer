from __future__ import annotations

import json
from types import MappingProxyType

import pytest

from src.models.tv_destination import TvDecision, TvPlan
from src.services.tv_destination_executor import TvDestinationExecutionResult
from src.services.tv_sync_report import write_tv_sync_reports


def test_tv_report_is_redacted_json_and_markdown(tmp_path) -> None:
    plan = TvPlan(
        "generation-1",
        (TvDecision("a", "plex_watchlist", "plex_add", 100, 1, "safe", tmdb_id=200, imdb_id="tt0000200"),),
        MappingProxyType({100: 1}),
        (),
        True,
    )
    execution = TvDestinationExecutionResult(plan, ("completed",), ())

    paths = write_tv_sync_reports(
        execution,
        blockers=("tv_apply_disabled",),
        report_dir=tmp_path,
        run_id=7,
        mode="report_only",
    )

    payload = json.loads(paths.json_path.read_text(encoding="utf-8"))
    assert payload["generation_id"] == "generation-1"
    assert payload["actions"][0]["tvdb_id"] == 100
    assert "secret" not in paths.json_path.read_text(encoding="utf-8").lower()
    assert "token" not in paths.markdown_path.read_text(encoding="utf-8").lower()
    assert "TV synchronization report" in paths.markdown_path.read_text(encoding="utf-8")


def test_tv_report_records_bounded_batch_and_recollection_contract(tmp_path) -> None:
    plan = TvPlan(
        "generation-1",
        (
            TvDecision(
                "add-100",
                "plex_watchlist",
                "plex_add",
                100,
                None,
                "plex_watchlist_desired",
                title="Private Title Must Not Appear",
            ),
            TvDecision(
                "remove-200",
                "plex_watchlist",
                "plex_remove",
                200,
                None,
                "plex_watchlist_not_desired",
            ),
        ),
        MappingProxyType({}),
        (),
        True,
    )
    execution = TvDestinationExecutionResult(
        plan,
        ("completed", "deferred_recollection_required"),
        (),
        attempted_plex_mutations=1,
        successful_plex_mutations=1,
        deferred_plex_mutations=1,
        recollection_required=True,
    )

    paths = write_tv_sync_reports(
        execution,
        blockers=(),
        report_dir=tmp_path,
        run_id=8,
        mode="apply",
        run_state="recollection_required",
        converged=False,
        final_report_required=True,
    )

    raw = paths.json_path.read_text(encoding="utf-8")
    payload = json.loads(raw)
    assert payload["run_state"] == "recollection_required"
    assert payload["recollection_required"] is True
    assert payload["final_report_required"] is True
    assert payload["converged"] is False
    assert payload["plex_batch"] == {
        "attempted": 1,
        "deferred": 1,
        "max_mutations": 50,
        "max_removals": 25,
        "successful": 1,
    }
    assert "Private Title" not in raw


def test_final_convergence_report_is_report_only_and_contains_no_mutation(tmp_path) -> None:
    plan = TvPlan(
        "generation-2",
        (
            TvDecision("keep", "plex_watchlist", "keep", 100, None, "desired"),
            TvDecision("preserve", "plex_watchlist", "preserve", None, None, "identity_missing"),
            TvDecision("skip", "sonarr", "skip", 200, None, "not_selected"),
        ),
        MappingProxyType({}),
        (),
        True,
    )
    execution = TvDestinationExecutionResult(plan, ("skipped", "skipped", "skipped"), ())

    paths = write_tv_sync_reports(
        execution,
        blockers=("tv_apply_disabled",),
        report_dir=tmp_path,
        run_id=9,
        mode="report_only",
        run_state="converged",
        converged=True,
        final_report_required=False,
    )

    payload = json.loads(paths.json_path.read_text(encoding="utf-8"))
    assert payload["mode"] == "report_only"
    assert payload["converged"] is True
    assert {row["action"] for row in payload["actions"]} == {"keep", "preserve", "skip"}


def test_report_rejects_false_convergence_with_pending_mutation(tmp_path) -> None:
    plan = TvPlan(
        "generation-3",
        (TvDecision("add", "plex_watchlist", "plex_add", 100, None, "desired"),),
        MappingProxyType({}),
        (),
        True,
    )

    with pytest.raises(ValueError, match="pending mutation"):
        write_tv_sync_reports(
            TvDestinationExecutionResult(plan, ("dry_run",), ()),
            blockers=(),
            report_dir=tmp_path,
            run_id=10,
            mode="report_only",
            run_state="converged",
            converged=True,
        )
