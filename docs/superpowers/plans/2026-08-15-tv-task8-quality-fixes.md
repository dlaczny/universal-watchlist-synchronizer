---
type: Backlog
title: TV Task 8 Quality Fixes Implementation Plan
description: Test-first plan for uncertain destination effects, supervised evidence, lease contention health, and collision-safe TV reports.
tags:
  - tv
  - scrob
  - plex
  - sonarr
  - sqlite
  - reporting
timestamp: 2026-08-15T00:00:00Z
version: 1.0.0
---

# TV Task 8 Quality Fixes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Task 8 fail closed after uncertain remote effects, emit complete source-neutral supervised evidence, preserve shared health during expected contention, and make lease/report edge cases collision-safe.

**Architecture:** `TvDecision` remains the immutable replay boundary and gains only normalized, bounded evidence fields. Execution separates external-effect completion from guarded SQLite persistence so a post-effect persistence failure becomes terminal `uncertain_effect`; report writing consumes only the plan and execution result. SQLite retains exact-token CAS behavior, while heartbeat and report file handling are corrected at the composition/report boundaries.

**Tech Stack:** Python 3.13, frozen dataclasses, SQLite, JSON/Markdown reports, pytest.

---

### Task 1: Uncertain External Effects

**Files:**
- Modify: `workers/vod-filter/src/services/tv_destination_executor.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_destination_executor.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_workflow_simulation.py`

- [ ] **Step 1: Write the failing executor test**

Inject a `record_action_effect()` failure after a successful first Plex call and assert `uncertain_effect`, no ownership/audit, no second remote call, stable redacted error, and recollection required.

- [ ] **Step 2: Verify RED**

Run `python -m pytest tests/vod_filter/test_tv_destination_executor.py -q`; expect the second remote call and failed-audit downgrade to violate the assertions.

- [ ] **Step 3: Implement the two-phase executor result**

Separate boundary execution from completed-effect persistence. A persistence or lease failure after an acknowledged remote mutation sets the current status to `uncertain_effect`, remaining executable statuses to `blocked_uncertain_effect`, appends only `<action_id>: uncertain_effect`, and stops.

- [ ] **Step 4: Verify GREEN and recollection simulation**

Run the executor and workflow files and assert a later invocation calls collection again before planning or mutation.

### Task 2: Source-Neutral Supervised Evidence

**Files:**
- Modify: `workers/vod-filter/src/models/tv_destination.py`
- Modify: `workers/vod-filter/src/services/tv_sync_planner.py`
- Modify: `workers/vod-filter/src/services/tv_sync_report.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_sync_planner.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_sync_report.py`

- [ ] **Step 1: Write failing truth-table/report snapshots**

Assert every backend show and relevant exact/opaque live row has a decision containing normalized identity outcome, L/W/C flags, exact current Plex presence, aggregate availability, selected-season availability, action/reason, execution status, stable errors, and planned-action/reason/status counts. Assert no title or secret is serialized.

- [ ] **Step 2: Verify RED**

Run the focused planner/report tests; expect missing fields, missing Sonarr no-op evidence, and missing count/error sections.

- [ ] **Step 3: Enrich decisions and planner output**

Add bounded defaulted evidence fields to `TvDecision`; populate them from verified backend and exact Plex observations. Emit `skip`, `keep`, or `preserve` Sonarr evidence for every backend no-op without creating a mutation.

- [ ] **Step 4: Render deterministic evidence**

Serialize the new facts, stable errors, `planned_action_counts`, `reason_counts`, and `execution_status_counts` in sorted JSON/Markdown order. Reject convergence if any status is deferred, failed, blocked, or uncertain.

### Task 3: Heartbeat, Reclaim, And Report File Safety

**Files:**
- Modify: `workers/vod-filter/sync_tv.py`
- Modify: `workers/vod-filter/src/services/tv_state_store.py`
- Modify: `workers/vod-filter/src/services/tv_sync_report.py`
- Test: `workers/vod-filter/tests/vod_filter/test_sync_tv_cli.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_state_store.py`
- Test: `workers/vod-filter/tests/vod_filter/test_tv_sync_report.py`
- Test: `workers/vod-filter/tests/vod_filter/test_worker_healthcheck.py`

- [ ] **Step 1: Write failing edge-case tests**

Assert initial lease contention leaves an existing healthy TV heartbeat byte-for-byte unchanged; completed predecessor claims do not gain `lease_lost`; and simultaneous same-clock rejected runs produce distinct existing report paths with no owner/token content.

- [ ] **Step 2: Verify RED**

Run state/report/health/CLI focused tests; expect heartbeat overwrite, terminal-reason poisoning, and report filename collision.

- [ ] **Step 3: Implement minimal boundary fixes**

Suppress heartbeat writes only for `tv_run_lease_unavailable`. Restrict reclaim reason updates to claims whose run was running. Give each report a non-secret random ID plus microsecond timestamp and publish each JSON/Markdown file through a unique temporary file and atomic replace.

- [ ] **Step 4: Verify GREEN**

Run the focused files and confirm stable redaction and collision-safe outputs.

### Task 4: Durable Contract And Final Gates

**Files:**
- Modify: `docs/architecture/tv_sync_read_model.md`
- Modify: `docs/runbooks/tv_sync_operations.md`
- Modify: `tests/test_tv_destination_plan_docs.py`

- [ ] **Step 1: Add failing documentation assertions, then update active docs**

Document `uncertain_effect`, complete supervised evidence, healthy-heartbeat preservation, running-only stale cleanup, and unique atomic reports without exposing titles or lease credentials.

- [ ] **Step 2: Run all validation**

Run focused Task 8/report/health/state/CLI/workflow tests, full worker tests, non-Mongo repository tests, compileall, OKF validation, and `git diff --check`.

- [ ] **Step 3: Commit cleanly**

Commit the reviewed diff as a separate commit atop `9004765` and verify `git status --short` is empty.
