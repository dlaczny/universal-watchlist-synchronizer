from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


def markdown_section(document: str, heading: str) -> str:
    marker = f"# {heading}\n"
    return document.split(marker, 1)[1].split("\n# ", 1)[0]


def normalized(document: str) -> str:
    return " ".join(document.split())


def test_tv_operations_document_report_only_before_apply() -> None:
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")

    assert "TV_SYNC_ENABLED=true" in runbook
    assert "TV_SYNC_APPLY=false" in runbook
    assert "TV_SYNC_ADOPT_EXISTING_DESTINATIONS=true" in runbook
    assert "Sonarr deletion" not in runbook.split("Reversible destination rollout", 1)[1]


def test_tv_contract_docs_describe_schema_v3_cutover_and_exact_identity() -> None:
    export = (ROOT / "docs/apis/export_endpoints.md").read_text(encoding="utf-8")
    read_model = (ROOT / "docs/architecture/tv_sync_read_model.md").read_text(
        encoding="utf-8"
    )
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(
        encoding="utf-8"
    )
    validation = (ROOT / "docs/runbooks/validation.md").read_text(encoding="utf-8")

    assert "schema-version-3" in export.lower()
    assert "destinationSync" in export
    assert "TVDB is mandatory for a Sonarr action" in export
    assert "An unstarted show selects Season 1" in read_model
    for document in (read_model, runbook):
        normalized_document = normalized(document)
        assert (
            "Schema-v3 is the only normal public and worker export contract"
            in normalized_document
        )
        assert (
            "Schema-v2 is internal persistence evidence only"
            in normalized_document
        )
    assert "schema-v3 export serialization" in validation
    normalized_validation = normalized(validation)
    assert "intermediate Task 6 branch" in normalized_validation
    assert (
        "worker parser remains schema-v2-only until Task 7"
        in normalized_validation
    )
    assert "must remain mutation-disabled" in normalized_validation
    assert (
        "Task 7 must replace it with strict schema-v3 parsing and schema-v2 rejection"
        in normalized_validation
    )


def test_system_boundary_separates_any_season_plex_from_selected_season_sonarr() -> None:
    boundaries = (ROOT / "docs/architecture/system_boundaries.md").read_text(
        encoding="utf-8"
    )
    normalized_boundaries = normalized(boundaries)

    assert "desired Plex Watchlist = L union ((W union C) intersect A)" in boundaries
    assert "`A` is available when any regular season" in normalized_boundaries
    assert (
        "Plex Watchlist eligibility does not use the selected season"
        in normalized_boundaries
    )
    assert "selected season confirmed unavailable" in normalized_boundaries


def test_rollout_ledger_records_completed_reversible_destination_stages() -> None:
    ledger = (ROOT / "docs/reports/tv_integration_rollout.md").read_text(encoding="utf-8")

    assert "57f23f0805dcd0e98703e39bfb9cd57e84641192" in ledger
    assert "| Report-only TV collection |" in ledger
    assert "| Supervised existing-Sonarr adoption |" in ledger
    assert "| Supervised reversible apply |" in ledger
    assert "| Second convergence pass |" in ledger
    assert ledger.count("Completed 2026-07-29") == 8
    assert "`TRAKT_HISTORY_SYNC_APPLY=false`" in ledger
    assert "all three TV cleanup/deletion gates false" in ledger


def test_roadmap_points_to_current_reversible_destination_plan() -> None:
    roadmap = (ROOT / "docs" / "backlog" / "roadmap.md").read_text(encoding="utf-8")

    assert "2026-07-24-tv-reversible-destination-sync.md" in roadmap
    assert "2026-07-13-tv-phase-3-reversible-destinations.md" not in roadmap


def test_active_tv_docs_activate_the_approved_scrob_source_design() -> None:
    roadmap = (ROOT / "docs/backlog/roadmap.md").read_text(encoding="utf-8")
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    read_model = (ROOT / "docs/architecture/tv_sync_read_model.md").read_text(
        encoding="utf-8"
    )
    trakt = (ROOT / "docs/integrations/trakt.md").read_text(encoding="utf-8")

    for document in (roadmap, runbook):
        assert "2026-08-05-scrob-tv-source-replacement-design.md" in document
        assert "2026-08-05-scrob-tv-source-replacement.md" in document

    assert "Scrob is the active repository runtime TV source" in normalized(read_model)
    assert "Historical runtime integration" in trakt


def test_tv_operations_document_the_approved_scrob_destination_contract() -> None:
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    read_model = (ROOT / "docs/architecture/tv_sync_read_model.md").read_text(
        encoding="utf-8"
    )

    assert "desired Plex Watchlist = L union ((W union C) intersect A)" in runbook
    assert "Scrob destination writes are prohibited" in runbook
    for document in (runbook, read_model):
        contract = normalized(document)
        assert "positive TVDB GUID is mutation authority" in contract
        assert "library title is discovery input only" in contract
        assert "50 Plex mutations" in contract
        assert "25 removals" in contract
        assert "exit code `4`" in contract
        assert "final report-only run" in contract
        assert "20-minute renewable SQLite run lease" in contract
        assert "`tv_run_lease_unavailable`" in contract
        assert "`tv_run_lease_lost`" in contract
        assert "atomic audit-and-ownership transaction" in contract
        assert "`uncertain_effect`" in contract
        assert "planned-action, reason, and execution-status counts" in contract
        assert "preserves the existing TV heartbeat" in contract
        assert "unique non-secret report ID" in contract
    assert "Require `converged=true`" in normalized(runbook)
    assert "executes no Sonarr or Plex mutation" in normalized(runbook)


def test_retained_v2_capture_uses_the_executable_production_loopback_settings() -> None:
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    migration = markdown_section(runbook, "Migrate Retained Schema-V2 TV State Into Scrob")

    expected_environment = """WATCHLIST_BASE_URL=http://127.0.0.1:5000
WATCHLIST_SYNC_KEY=...
WATCHLIST_ALLOW_PRIVATE_HTTP=true"""
    assert expected_environment in migration
    normalized_migration = normalized(migration)
    assert "`true` is allowed only for literal loopback, RFC1918, or ULA HTTP" in normalized_migration
    assert "`false` remains required for HTTPS and non-private contexts" in normalized_migration
    assert (
        "Hostnames such as `localhost` and public or reserved IP addresses are rejected"
        in normalized_migration
    )

    capture = migration.index("python3 scripts/capture-retained-tv-v2.py")
    checksum = migration.index("sha256sum -c", capture)
    builder = migration.index("python3 scripts/build-scrob-migration.py", checksum)
    apply = migration.index("python3 scripts/apply-scrob-migration.py", builder)
    build_report_binding = migration.index(
        "--build-report /opt/watchlist-prod/migrations/scrob-tv/build-report.json",
        apply,
    )
    reconcile = migration.index("python3 scripts/reconcile-scrob-migration.py", apply)
    assert capture < checksum < builder < apply < build_report_binding < reconcile
    assert "publishes a protected `status=pending` report first" in normalized_migration
    assert "then atomically publishes the archive" in normalized_migration
    assert "replaces the report with final `status=built`" in normalized_migration
    assert "The final report contains the exact archive SHA-256" in normalized_migration
    assert (
        "fails closed before login unless the report is final and that digest matches"
        in normalized_migration
    )
    assert "A failure before the pending marker is published has not started a build" in normalized_migration
    assert (
        "proceed to the v3 deployment only after the builder/apply/reconcile sequence below succeeds"
        in normalized_migration
    )


def test_current_scrob_hold_disables_apply_and_preserves_writer_isolation() -> None:
    ledger = (ROOT / "docs/reports/tv_integration_rollout.md").read_text(encoding="utf-8")
    current_status = markdown_section(ledger, "Current Status: Scrob Cutover Hold")

    assert "`TV_SYNC_APPLY=false`" in current_status
    assert "`TV_SYNC_APPLY=true`" not in current_status
    assert "worker is the sole Sonarr and Plex Watchlist writer" in current_status


def test_scrob_runtime_contract_is_active_and_complete() -> None:
    read_model = (ROOT / "docs/architecture/tv_sync_read_model.md").read_text(
        encoding="utf-8"
    )
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    source_boundary = markdown_section(read_model, "Source And Publication Boundary")
    publication_flow = markdown_section(read_model, "Publication Flow")
    safety_boundary = markdown_section(runbook, "Safety Boundary")
    assert "# Inspect The Backend Generation\n" in runbook
    runtime_inspection = markdown_section(runbook, "Inspect The Backend Generation")

    normalized_boundary = normalized(source_boundary)
    assert "Scrob is the active repository runtime TV source" in normalized_boundary
    assert "retained schema-v2 generations" in normalized_boundary
    assert "migration and rollback only" in normalized_boundary
    normalized_safety_boundary = normalized(safety_boundary)
    assert "Scrob is the active repository runtime TV source" in normalized_safety_boundary
    assert "former Trakt routes return `410 Gone`" in normalized_safety_boundary
    assert "no Trakt OAuth, client, token-protection, or scheduler service is registered" in normalized_safety_boundary
    for route in (
        "GET /lists/{configured-list-id}",
        "GET /history?page=N&page_size=100&type=episode",
        "GET /history/next-up?include_hidden=true",
    ):
        assert route in source_boundary
        assert route in runtime_inspection
    for document in (source_boundary, runtime_inspection):
        assert "GET /history/continue-watching" in document
        assert "must not use capped" in normalized(document)
    assert "source race" in publication_flow
    assert "candidate is rejected" in publication_flow
    assert "previous published pointer remains readable" in publication_flow
    for active_section in (source_boundary, publication_flow, safety_boundary):
        assert "After cutover" not in active_section
        assert "after cutover" not in active_section


def test_active_okf_concepts_do_not_prescribe_retired_trakt_runtime() -> None:
    local_development = (ROOT / "docs/runbooks/local_development.md").read_text(
        encoding="utf-8"
    )
    ownership = (ROOT / "docs/decisions/backend_owns_integrations.md").read_text(
        encoding="utf-8"
    )
    sync_run = (ROOT / "docs/data_models/sync_run.md").read_text(encoding="utf-8")
    pipeline = (ROOT / "docs/architecture/sync_pipeline.md").read_text(
        encoding="utf-8"
    )
    priority = (ROOT / "docs/decisions/sync_correctness_priority.md").read_text(
        encoding="utf-8"
    )
    architecture_index = (ROOT / "docs/architecture/index.md").read_text(
        encoding="utf-8"
    )
    integrations_index = (ROOT / "docs/integrations/index.md").read_text(
        encoding="utf-8"
    )
    mongodb = (ROOT / "docs/integrations/mongodb.md").read_text(encoding="utf-8")
    tmdb = (ROOT / "docs/integrations/tmdb.md").read_text(encoding="utf-8")
    runbooks_index = (ROOT / "docs/runbooks/index.md").read_text(encoding="utf-8")

    normalized_local = normalized(local_development)
    for setting in (
        "Scrob:BaseUrl",
        "Scrob:AllowPrivateLanHttp",
        "Scrob:ApiKey",
        "Scrob:ListId",
    ):
        assert setting in local_development
    assert "ValidateOnStart" in local_development
    assert "three retired Trakt routes return `410 Gone`" in normalized_local
    assert "disposable Trakt connection" not in local_development
    assert "DataProtection__KeyRingPath" not in local_development

    normalized_ownership = normalized(ownership)
    assert "backend owns Letterboxd, Scrob, TMDB" in normalized_ownership
    assert "Trakt collection and schema-v2 state remain only as migration and rollback evidence" in normalized_ownership
    assert "Trakt device/OAuth credentials and the persistent key ring remain server-side" not in ownership

    normalized_sync_run = normalized(sync_run)
    assert "Scrob source-fingerprint" in normalized_sync_run
    assert "scheduled full sync" in normalized_sync_run
    assert "No live Trakt activity cursor or Trakt pagination" in normalized_sync_run
    assert "A Trakt source, pagination" not in sync_run

    assert "Scrob and TMDB" in pipeline
    assert "separate Phase 1 TV pipeline reads Trakt" not in pipeline
    assert "Scrob TV read model" in priority
    assert "backend-only Trakt TV read model" not in priority
    assert "Scrob TV generations" in architecture_index
    assert "Trakt TV generations" not in architecture_index
    assert "Historical Trakt migration and rollback evidence" in integrations_index
    assert "Protected TV watchlist, progress, schedules, and status source" not in integrations_index
    assert "Historical encrypted device/OAuth connection" in mongodb
    assert "One encrypted device/OAuth connection" not in mongodb
    assert "Scrob owns those source facts" in tmdb
    assert "enriches each canonical Scrob source show" in normalized(tmdb)
    assert "Trakt owns TV membership and progress" not in tmdb
    assert "Scrob/schema-v3 operation" in runbooks_index
    assert "Phase 1 Trakt read-model operation" not in runbooks_index


def test_scrob_progress_and_destination_rules_keep_their_distinct_boundaries() -> None:
    read_model = (ROOT / "docs/architecture/tv_sync_read_model.md").read_text(
        encoding="utf-8"
    )
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    semantics = markdown_section(read_model, "Reversible Destination Semantics")
    safety_boundary = markdown_section(runbook, "Safety Boundary")

    normalized_read_model = normalized(read_model)
    normalized_semantics = normalized(semantics)
    assert "Scrob's configured read-only Plex completed-watch-history pull is approved" in normalized_read_model
    assert "required for automatic progress" in normalized_read_model
    assert "any regular season is available" in normalized_semantics
    assert "any-season Plex rule never changes Sonarr's independently selected-season rule" in normalized_semantics
    assert "selected season confirmed unavailable permits Sonarr" in normalized_semantics
    assert "Plex completed-watch-history pull is approved" in normalized(safety_boundary)


def test_historical_trakt_oauth_material_is_subordinate_and_not_executable_during_hold() -> None:
    trakt = (ROOT / "docs/integrations/trakt.md").read_text(encoding="utf-8")

    assert "## Historical OAuth And API Lifecycle (Do Not Execute During Hold)" in trakt
    oauth_section = trakt.split(
        "## Historical OAuth And API Lifecycle (Do Not Execute During Hold)", 1
    )[1].split("\n# ", 1)[0]
    assert "Do not execute this lifecycle during the current rollback hold" in oauth_section


def test_retention_rollback_requires_a_release_compatible_runtime_bundle() -> None:
    runbook = (ROOT / "docs/runbooks/tv_sync_operations.md").read_text(encoding="utf-8")
    rollback = runbook.split("## 7. Roll Back Safely", 1)[1].split("\n# Evidence", 1)[0]
    normalized_rollback = normalized(rollback)

    assert "Trakt__ActivityPollInterval" not in rollback
    assert "verified pre-v3 Trakt-capable release" in normalized_rollback
    assert "preserved release-specific Compose file" in normalized_rollback
    assert "protected release-specific backend configuration" in normalized_rollback
    assert "matching persistent Data Protection key ring" in normalized_rollback
    assert (
        "must not use the current schema-v3 Compose file or backend environment"
        in normalized_rollback
    )
    assert "keep `watchlist-api` stopped and escalate" in normalized_rollback


def test_rollout_ledger_records_redacted_production_evidence() -> None:
    rollout_ledger = (ROOT / "docs" / "reports" / "tv_integration_rollout.md").read_text(
        encoding="utf-8"
    )

    for evidence in (
        "Trakt connected",
        "First complete generation published",
        "251/251",
        "The release remains read-only.",
    ):
        assert evidence in rollout_ledger


def test_rollout_ledger_allows_audit_pointers_but_prohibits_secret_material() -> None:
    rollout_ledger = (ROOT / "docs" / "reports" / "tv_integration_rollout.md").read_text(
        encoding="utf-8"
    )
    policy = " ".join(rollout_ledger.split())

    assert "non-secret generation identifiers or publish pointers" in policy
    for prohibited_material in (
        "access/refresh tokens",
        "client secrets",
        "authorization headers",
        "raw private upstream payloads",
    ):
        assert prohibited_material in rollout_ledger


def test_historical_phase_order_gate_does_not_block_active_destination_plan() -> None:
    program = (
        ROOT / "docs" / "superpowers" / "plans" / "2026-07-13-tv-integration-program.md"
    ).read_text(encoding="utf-8")

    assert "Historical Phase Order And Entry Gates (Superseded for Active Release Ordering)" in program
    assert "does not block the active 2026-07-24 destination plan" in program
    for blocked_phase in (
        "Phase 4: Concluded-Season Cleanup (blocked)",
        "Phase 5: Terminal-Series Cleanup And Revival (blocked)",
    ):
        assert blocked_phase in program


def test_active_destination_plan_allows_non_secret_audit_pointers() -> None:
    active_plan = (
        ROOT / "docs" / "superpowers" / "plans" / "2026-07-24-tv-reversible-destination-sync.md"
    ).read_text(encoding="utf-8")
    policy = " ".join(active_plan.split())

    assert "non-secret generation identifier or publish pointer" in policy
    for prohibited_material in (
        "credentials",
        "token material",
        "titles",
        "raw private upstream payloads",
    ):
        assert prohibited_material in active_plan
