from __future__ import annotations

import json
from pathlib import Path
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


def test_report_serializes_complete_bounded_evidence_errors_and_count_classes(
    tmp_path,
) -> None:
    decision = TvDecision(
        "generation-4:plex_watchlist:100:1:keep",
        "plex_watchlist",
        "keep",
        100,
        1,
        "plex_watchlist_desired",
        tmdb_id=200,
        imdb_id="tt0000200",
        title="Private Title Must Never Appear",
        identity_outcome="verified",
        plex_library_present=True,
        scrob_watchlist=False,
        scrob_next_up=True,
        plex_watchlist_present=True,
        any_regular_season_availability="available",
        selected_season_availability="confirmed_unavailable",
    )
    plan = TvPlan("generation-4", (decision,), MappingProxyType({100: 1}), (), True)
    execution = TvDestinationExecutionResult(
        plan,
        ("uncertain_effect",),
        (
            "generation-4:plex_watchlist:100:1:keep: uncertain_effect",
            "https://private.example/?token=secret",
        ),
        recollection_required=True,
        uncertain_effect=True,
    )

    paths = write_tv_sync_reports(
        execution,
        blockers=(),
        report_dir=tmp_path,
        run_id=11,
        mode="apply",
        run_state="recollection_required",
    )

    raw = paths.json_path.read_text(encoding="utf-8")
    payload = json.loads(raw)
    assert payload["actions"] == [
        {
            "action": "keep",
            "action_id": "generation-4:plex_watchlist:100:1:keep",
            "any_regular_season_availability": "available",
            "destination": "plex_watchlist",
            "identity_outcome": "verified",
            "imdb_id": "tt0000200",
            "plex_library_present": True,
            "plex_watchlist_present": True,
            "reason": "plex_watchlist_desired",
            "scrob_next_up": True,
            "scrob_watchlist": False,
            "selected_season_availability": "confirmed_unavailable",
            "selected_season_number": 1,
            "status": "uncertain_effect",
            "tmdb_id": 200,
            "tvdb_id": 100,
        }
    ]
    assert payload["execution_errors"] == [
        "execution_error_redacted",
        "generation-4:plex_watchlist:100:1:keep: uncertain_effect",
    ]
    assert payload["planned_action_counts"] == {"keep": 1}
    assert payload["reason_counts"] == {"plex_watchlist_desired": 1}
    assert payload["execution_status_counts"] == {"uncertain_effect": 1}
    assert "Private Title" not in raw
    assert "private.example" not in raw
    assert "token=secret" not in raw
    markdown = paths.markdown_path.read_text(encoding="utf-8")
    assert "- Report ID:" in markdown
    assert "Identity outcome" in markdown
    assert "Execution errors" in markdown


@pytest.mark.parametrize(
    "status",
    [
        "deferred_recollection_required",
        "error",
        "uncertain_effect",
        "blocked_uncertain_effect",
    ],
)
def test_final_convergence_rejects_nonfinal_execution_status(tmp_path, status: str) -> None:
    plan = TvPlan(
        "generation-5",
        (TvDecision("keep", "plex_watchlist", "keep", 100, None, "desired"),),
        MappingProxyType({}),
        (),
        True,
    )

    with pytest.raises(ValueError, match="execution status"):
        write_tv_sync_reports(
            TvDestinationExecutionResult(plan, (status,), ()),
            blockers=(),
            report_dir=tmp_path,
            run_id=12,
            mode="report_only",
            run_state="converged",
            converged=True,
        )


def test_report_files_publish_by_atomic_replace(
    tmp_path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    plan = TvPlan(
        "generation-6",
        (TvDecision("skip", "sonarr", "skip", 100, 1, "not_selected"),),
        MappingProxyType({100: 1}),
        (),
        True,
    )
    replaced: list[Path] = []
    real_replace = Path.replace

    def tracking_replace(source: Path, target: Path) -> Path:
        replaced.append(Path(target))
        return real_replace(source, target)

    monkeypatch.setattr(Path, "replace", tracking_replace)
    paths = write_tv_sync_reports(
        TvDestinationExecutionResult(plan, ("dry_run",), ()),
        blockers=(),
        report_dir=tmp_path,
        run_id=13,
        mode="report_only",
    )

    assert replaced == [paths.json_path, paths.markdown_path]
    assert not tuple(tmp_path.glob("*.tmp-*"))
