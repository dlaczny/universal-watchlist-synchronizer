---
type: Runbook
title: TV Sync Operations
description: Safely operate the Scrob-sourced TV read model and retain historical Trakt rollback evidence.
tags:
  - tv
  - scrob
  - sonarr
  - plex
  - operations
timestamp: 2026-09-01T00:00:00Z
version: 1.15.0
---

# Safety Boundary

The approved [Scrob TV source replacement
design](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
and [implementation
plan](../superpowers/plans/2026-08-05-scrob-tv-source-replacement.md) govern
this runbook. Scrob is the active repository runtime TV source and schema v3 is
the only normal public and worker contract. It is source-only: Scrob destination writes are prohibited,
including direct Sonarr/Radarr writes, Plex
Watchlist push, and Plex-Watchlist-to-arr automation. The backend remains the
only Scrob and TMDB client. The worker remains the sole Sonarr and Plex
Watchlist writer.

The former Trakt routes return `410 Gone` with
`code=trakt_integration_retired`, and no Trakt OAuth, client, token-protection,
or scheduler service is registered. Retained schema-v2 generations, the
protected `trakt_connections` collection, the prior release, backup, and historical
evidence remain migration and rollback material only.

The current production state is a rollback hold. Make no new Trakt read, OAuth,
API, or rollout attempt; keep `TV_SYNC_APPLY=false`; preserve the prior
API/worker release, retained schema-v2 generation, `trakt_connections`, Mongo
backup, worker SQLite, and redacted evidence until the Scrob migration and
rollback window closes.

The TV worker consumes one immutable schema-v3 export and independently
collects Sonarr, Plex TV-library, Plex Watchlist, and SQLite
state before it plans. Schema-v3 is the only normal public and worker export
contract. Schema-v2 is internal persistence evidence only for protected
rollback and migration workflows; it must never be supplied to a worker or
drive a destination mutation. Do not call Scrob from the worker or infer a
destination action from a missing export: `404` means no published generation,
not an empty desired state.

Only `watchlist-api` publishes TV generations to MongoDB. The worker has no
MongoDB generation-write path: it reads the backend export and writes only its
local SQLite audit plus destination reports/actions. It may remain running
during a generation backup after the API is stopped, provided no other backend
instance or manual sync writer exists.

Keep the committed and host defaults false:

```text
TV_SYNC_ENABLED=false
TV_SYNC_APPLY=false
TV_SYNC_ADOPT_EXISTING_DESTINATIONS=false
TRAKT_HISTORY_SYNC_APPLY=false
TV_SYNC_ALLOW_SEASON_FILE_DELETION=false
TV_SYNC_ALLOW_TERMINAL_SERIES_DELETION=false
TV_SYNC_ALLOW_NO_RECYCLE_BIN_DELETE=false
```

`TV_SYNC_ENABLED=true` enables TV collection and reporting only.
`TV_SYNC_APPLY=true` is only a host gate; an action also requires an explicit
`sync_tv.py --apply`. Adoption additionally requires
`TV_SYNC_ADOPT_EXISTING_DESTINATIONS=true`. Never set a history or cleanup
switch true for this release.

Only the following destination transitions are in scope: exact-TVDB Sonarr
lookup/add, series and selected-season monitoring, selected-season aired and
unwatched episode search, and exact Plex Watchlist add/remove. Plex library
media, legacy backend/worker Plex episode-history ingestion, Plex, Scrob, or
Trakt history writes, movie state, Android, and Sonarr file, season, or
whole-series removal are prohibited. Scrob's configured read-only Plex
completed-watch-history pull is approved and required for automatic progress;
it is not a backend or worker Plex-history operation.

# Prepare The Independently Managed Scrob Service

These commands package the approved target; they do not authorize running it
while the current rollback hold is active. Scrob has its own Compose project,
environment file, container, app-data volume, and PostgreSQL volume. None is
part of `deploy/production/compose.yaml`, so Scrob lifecycle operations must
not recreate, stop, or remove the API or worker.

The approved image is the multi-architecture OCI index for
`ghcr.io/ellite/scrob:1.52.1-omnibus`, pinned as:

```text
ghcr.io/ellite/scrob:1.52.1-omnibus@sha256:9c62a92d2952ff53445f9b95c785d9ecb9dd628698f4398667359129d9eeb0dd
```

Because Scrob is an independently managed Compose project, the backend
container cannot reach it through `localhost` or a `scrob` service name. The
production backend environment uses the explicit host-LAN authority
`Scrob__BaseUrl=http://192.168.50.163:7330` with
`Scrob__AllowPrivateLanHttp=true`. Set the protected `Scrob__ApiKey` and the
positive immutable dedicated `Scrob__ListId` before deployment; the deployer
checks their presence without printing values and backend option validation
fails startup on an invalid contract. Keep the exact five-minute source poll,
six-hour scheduled full interval, and bounded startup jitter from the checked-in
example.

`scripts/resolve-scrob-image.sh` accepts only `1.52.1-omnibus` and prints the
immutable reference. A different output blocks release review. The service
binds only `192.168.50.163:7330`, caps itself at one CPU and 1200 MiB, keeps
registrations disabled explicitly, and persists `/app/backend/data` separately
from `/app/postgres/data`. The first user can still register under Scrob's
bootstrap rule; account, list, and API-key bootstrap belongs to the later
cutover task.

Create `/opt/watchlist-prod/scrob/scrob.env` from the example without printing
its values. Generate `SECRET_KEY` with `openssl rand -hex 32`, keep the file
outside Git, and require exact mode `0600`. The only accepted keys are that
64-character lowercase hexadecimal `SECRET_KEY`, numeric `PUID`, and numeric
`PGID`; any extra key fails closed:

```bash
install -d -m 0700 /opt/watchlist-prod/scrob
install -m 0600 deploy/scrob/scrob.env.example \
  /opt/watchlist-prod/scrob/scrob.env
chmod 0600 /opt/watchlist-prod/scrob/scrob.env
```

The later approved dark-deploy stage runs:

```bash
cd /opt/watchlist-prod/repository
scripts/deploy-scrob.sh
```

The deployer validates the independent Compose file before starting anything
and records only numeric resource observations and health hashes. Every Compose
call explicitly selects project `watchlist-scrob`; an inherited
`COMPOSE_PROJECT_NAME` cannot redirect the lifecycle operation. The deployer
requires a local Unix-socket Docker endpoint, obtains `DockerRootDir`
structurally from Docker, and applies the disk gate to the filesystem that
actually stores Docker data. A remote endpoint, missing data root, or relative
data-root path fails closed before Scrob starts. Its conservative gates require
at least one CPU, at least 1800 MiB total memory, at least 1024 MiB available
memory, memory pressure `some avg10` no greater than `1.00`, at least 4096 MiB
free on the Docker data-root filesystem, and a healthy local API at
`http://127.0.0.1:5000/healthz`. It checks the available-memory, memory
pressure, Docker data-root disk space, and exact API-health body again after
Scrob becomes healthy. Any failed gate stops only the exact Scrob Compose
service and leaves both Scrob volumes intact and dark. It never invokes the
API/worker Compose project. Do not weaken the API health comparison or a
resource threshold to force the one-CPU, two-GiB host through this gate.
Deploy, backup, and restore verification take the same
`/opt/watchlist-prod/scrob.lock`, so no operation can recreate or restart
Scrob while another operation has quiesced its writers.

## Back Up Scrob

After a healthy approved Scrob deployment, create one restricted backup:

```bash
cd /opt/watchlist-prod/repository
scripts/backup-scrob.sh
```

The script stops the Scrob backend and frontend under Supervisor while keeping
the embedded PostgreSQL process available, captures exact aggregate table and
row counts, writes a custom-format `pg_dump`, and archives the app-data volume.
Before any container action, it captures the Compose-selected 64-hex container
ID and validates the exact immutable image plus Compose project/service labels.
It revalidates and uses that ID for each exec, copy, restart, health, and
cleanup action; a replaced or mismatched container fails closed. Cleanup
removes the in-container temporary directory only after this invocation
created it. A trap always attempts to restart the backend and frontend, keeps
the writers marked quiesced until health succeeds, and retries recovery during
failure handling when an earlier recovery attempt was incomplete. Output is
limited to protected artifact paths, SHA-256 checksums, byte sizes, and
redacted aggregate counts. Preserve the entire mode-`0700` backup directory;
do not copy individual files without its mode-`0600` manifest. The manifest is
published by an atomic rename only after both restricted artifacts, their
checksums, sizes, and redacted counts are complete.

## Verify A Scrob Restore

Verify a backup without touching either production volume:

```bash
cd /opt/watchlist-prod/repository
scripts/restore-scrob-backup.sh \
  /opt/watchlist-prod/backups/scrob/<backup-id>
```

The restore verifier requires the backup directory to be an exact mode-`0700`
directory. The manifest, PostgreSQL dump, and app-data archive must each be an
exact mode-`0600` regular non-symlink file with one hard link. The accepted
owner policy is exact: each directory or file must be owned by the effective
invoking UID or by root (`UID 0`). Checksums, positive artifact sizes, archive
paths, and the protected environment-file mode are validated before any Docker
mutation.

The verifier preflights that every generated exact container, network, and
volume name is absent. It records each named-resource creation attempt before
calling Docker, so its exit trap also handles the case where the daemon created
the resource but the client returned failure. Cleanup inspects every attempted
exact name and removes it only when its type, name, restore label, and relevant
driver/internal-network/image/network identity all match this invocation. A
missing resource needs no cleanup; an unlabeled or conflicting resource is
preserved and causes a hard failure.

The verifier restores into uniquely named, labeled temporary volumes on a
uniquely named, labeled Docker `--internal` network, publishes the temporary UI
only through a Docker-assigned `127.0.0.1` port, and starts the exact pinned
image. The internal network has no external route, so restored provider
credentials or schedules cannot reach LAN or Internet services. Health before
and after database replacement, exact aggregate database counts, and the
app-file count must match the backup. Production volumes are never restore
targets. Restoring into production requires a separate supervised incident
procedure and explicit authorization.

Stateful local shell tests prove command ordering and failure cleanup without a
Docker daemon. They are not an exact-image integration result. Task 12 must run
one successful backup plus isolated restore smoke on the deployment host with
the approved immutable Scrob image before production cutover.

# Migrate Retained Schema-V2 TV State Into Scrob

This is a one-time, report-first cutover operation. It does not authorize a
deployment, a Trakt call, a destination apply, or deletion of any retained
schema-v2 generation. Run it only after the pinned Scrob service and its
backup/restore smoke have passed. Keep the production rollback hold, deploy
timer, backend TV scheduling, and worker apply inactive throughout migration.

Capture the exact current schema-v2 worker export **before deploying the
v3-only backend**, while the retained/rollback v2 API is healthy. The capture
route validates the current pointer, manifest, and immutable generation before
returning `/api/export/tv/sync-state`; a schema-v2 value obtained any other way
is not equivalent. The checksum-verified Mongo dump remains mandatory rollback
evidence, but it is not directly the worker envelope and is not the input to
the migration builder. The export, environment files, archive, and evidence
must be regular non-symlink files owned by the effective operator or root,
have one hard link, and use exact mode `0600`.
Use a mode-`0700` directory on a local filesystem. Never put a password, API
key, HMAC key, URI, title, or raw export in a command argument, terminal
transcript, ticket, or report.

The protected directory and every ancestor are an operator trust boundary:
root or the effective operator must own them, and no other user may write,
rename, or replace them. Confirm the mount is local before running the tools.
The scripts validate the immediate directory and protected files, including
mode, ownership, links, and post-open identity, but portable Python cannot
prove the ancestor ACLs or local-mount property. Do not run from `/tmp`, a
shared home, a network mount, or any directory whose ancestors fail this
precondition.

Create `capture-v2.env` without echoing or passing its values on a command
line. It has exactly these keys:

```text
WATCHLIST_BASE_URL=http://127.0.0.1:5000
WATCHLIST_SYNC_KEY=...
WATCHLIST_ALLOW_PRIVATE_HTTP=true
```

These are the executable values for the known production retained-v2 API.
`true` is allowed only for literal loopback, RFC1918, or ULA HTTP. Hostnames
such as `localhost` and public or reserved IP addresses are rejected. `false`
remains required for HTTPS and non-private contexts; do not use this opt-in to
weaken transport policy for another endpoint.

Then capture and checksum the validated envelope while the v2 API is still the
running release:

```bash
umask 077
install -d -m 0700 /opt/watchlist-prod/migrations/scrob-tv
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/capture-v2.env
python3 scripts/capture-retained-tv-v2.py \
  --env-file /opt/watchlist-prod/migrations/scrob-tv/capture-v2.env \
  --output /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json
sha256sum /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json \
  > /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json.sha256
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json.sha256
sha256sum -c /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json.sha256
```

The capture client reads its base URL and sync key only from that protected
file, ignores ambient proxies and cookies, rejects redirects, bounds response
and JSON work, and writes canonical raw JSON atomically with mode `0600`. It
accepts only schema version `"2"` with the required current-generation
envelope. A v3 response, pointer/manifest validation error, unsafe file,
malformed response, or non-`200` status blocks migration. Record only command
status and the checksum; never copy the body, URI, key, IDs, or titles into
logs or rollout notes. Preserve the capture and checksum, then proceed to the
v3 deployment only after the builder/apply/reconcile sequence below succeeds.

Build the deterministic identity-only archive and redacted build report:

```bash
umask 077
install -d -m 0700 /opt/watchlist-prod/migrations/scrob-tv
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json
python3 scripts/build-scrob-migration.py \
  --input /opt/watchlist-prod/migrations/scrob-tv/retained-tv-v2.json \
  --archive /opt/watchlist-prod/migrations/scrob-tv/scrob-tv-migration.zip \
  --report /opt/watchlist-prod/migrations/scrob-tv/build-report.json
```

The builder accepts only the exact protected schema-v2 worker contract. It
emits identity-only `user-profile.json`, `lists-watchlist.json`, and numbered
`watched-history-N.json` members. Active watchlist shows use only positive TMDB
identity. Completed regular episodes retain a canonical known UTC timestamp or
explicit `null`; specials and malformed, missing, or uncertain identities are
counted under stable redacted reasons. Duplicate episodes collapse
deterministically to the latest known timestamp. Rebuilding the same input
must produce byte-identical ZIP content. After preparing and preflighting every
artifact, the builder publishes a protected `status=pending` report first,
then atomically publishes the archive, and finally replaces the report with
final `status=built`. Each publication is mode `0600` and fsyncs its parent.
The final report contains the exact archive SHA-256. Apply rereads both
protected files and fails closed before login unless the report is final and
that digest matches. An archive or final-report failure therefore leaves the
pending marker, so neither an old archive nor a newly published archive is
authorized. A failure before the pending marker is published has not started a
build; the prior pair may remain intact, but the failed command does not
authorize using it as the requested replacement. If any output already exists,
it must already be a single-link, owner/root-owned regular file with exact mode
`0600`; this applies to the capture, archive, build report, apply evidence, and
reconciliation report.

Create `/opt/watchlist-prod/migrations/scrob-tv/scrob-migration.env` without
echoing its values. It has this exact allowlist and no other keys:

```text
SCROB_BASE_URL=...
SCROB_USERNAME=...
SCROB_PASSWORD=...
SCROB_API_KEY=...
SCROB_ALLOW_PRIVATE_HTTP=false
```

Keep `SCROB_ALLOW_PRIVATE_HTTP=false` for HTTPS. Plain HTTP is accepted only
with an explicit `true` and a literal loopback or private-LAN IP; public HTTP,
hostnames over HTTP, user-info, paths, query strings, and fragments fail
closed. Private-LAN means RFC1918 IPv4 or ULA IPv6; link-local, unspecified,
reserved, and multicast addresses are rejected. The migration client ignores
ambient proxies and cookies, does not follow redirects, uses the default TLS
verifier, and bounds socket connection/read time, response, JSON, pagination,
archive, and import-poll work. Operating-system DNS resolution for an HTTPS
hostname is outside the Python socket deadline; use a host resolver with its
own bounded policy, or a certificate-valid literal address, when that latency
must be strictly bounded.

Apply once, then repeat once to prove idempotency:

```bash
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/scrob-migration.env
python3 scripts/apply-scrob-migration.py \
  --archive /opt/watchlist-prod/migrations/scrob-tv/scrob-tv-migration.zip \
  --build-report /opt/watchlist-prod/migrations/scrob-tv/build-report.json \
  --env-file /opt/watchlist-prod/migrations/scrob-tv/scrob-migration.env \
  --evidence /opt/watchlist-prod/migrations/scrob-tv/scrob-evidence.json
```

The apply step logs in through `POST /auth/login`, finds or creates exactly one
owned private list named `TV Watchlist`, and reads its exact membership before
mutation. It imports history with `watched=true` and `lists=false`, waits for
the matching manual import job to complete with exact integer zero error
counts, then adds missing series to that dedicated list through
`POST /lists/{id}/items`. The built-in Scrob `__watchlist__` import target is
intentionally not used. Existing membership/history must be an exact subset of
the migration source before import; additional rows, duplicates, or timestamp
conflicts stop the operation. Final membership and history must equal the
source exactly. Next Up is collected as read-only evidence and is never
written. A repeat may submit the same watched archive, relying on the pinned
Scrob `1.52.1` exact `(media_id, watched_at)` deduplication contract, but it
must not create another list, list item, or history row. The bearer token is
kept only in mutable memory and overwritten on every exit path.

Create a separate protected HMAC environment file without printing the key:

```bash
umask 077
openssl rand -hex 32 \
  | sed 's/^/SCROB_MIGRATION_HMAC_KEY=/' \
  > /opt/watchlist-prod/migrations/scrob-tv/reconcile.env
chmod 0600 /opt/watchlist-prod/migrations/scrob-tv/reconcile.env
python3 scripts/reconcile-scrob-migration.py \
  --archive /opt/watchlist-prod/migrations/scrob-tv/scrob-tv-migration.zip \
  --evidence /opt/watchlist-prod/migrations/scrob-tv/scrob-evidence.json \
  --hmac-env-file /opt/watchlist-prod/migrations/scrob-tv/reconcile.env \
  --report /opt/watchlist-prod/migrations/scrob-tv/reconcile-report.json
```

The reconciliation report contains only counts, stable reason codes, and
HMAC-SHA256 digests. Matching expected/actual membership digests and matching
expected/actual completed-episode digests, with zero missing, additional,
duplicate, and conflicting rows, are mandatory. Exit `2`, `status=mismatch`,
any mismatch reason, a failed/unknown import, an unsafe input/output, or a
nonzero/ill-typed error counter blocks cutover. Preserve the protected source,
archive, build report, evidence, reconciliation report, HMAC environment, and
verified Mongo/Scrob backups until the rollback window closes. Do not paste
their contents into operational notes.

# Inspect The Backend Generation

Do not run a TV source sync while the current rollback hold is active. After
the reviewed repository release is deployed in report-only mode, use the
host-local sync key without printing it. Sync routes require
`X-Watchlist-Sync-Key`; browse, status, and exports do not.

```bash
curl -fsS -X POST -H "X-Watchlist-Sync-Key: $SYNC_KEY" \
  http://127.0.0.1:5000/api/sync/tv
curl -fsS http://127.0.0.1:5000/api/sync/status
curl -fsS http://127.0.0.1:5000/api/export/tv/sync-state
```

Confirm the export has `schemaVersion: "3"`, source-neutral Scrob membership
facts, and a `destinationSync` object. The backend must have collected only
`GET /lists/{configured-list-id}`, fully paginated
`GET /history?page=N&page_size=100&type=episode`, and
`GET /history/next-up?include_hidden=true`; it must not use capped Continue
Watching (`GET /history/continue-watching`). `destinationSync.capable=false`, a stale or raced source fingerprint,
any duplicate identity, or a collection error is a stop condition. The retained
`mutationCapable=false` value is expected and is not a reason to change a
history or cleanup flag.

TVDB is mandatory for Sonarr. Missing, nonpositive, or conflicting TVDB IDs
are report blockers, not candidates for title/year matching. Plex needs an
exact positive TVDB GUID; known TMDB/IMDb GUIDs must agree with the backend
mapping for that same TVDB show. An unknown or ambiguous Plex row must be
reported and preserved.
In the current Plex identity model, a positive TVDB GUID is mutation authority;
known TMDB or IMDb GUIDs are conflict checks and title matching never grants
authority. A nonblank live-library title is discovery input only, and Plex
Discover must return one show whose GUID evidence is compatible with that
TVDB-anchored identity before an add. A missing library title, conflicting
GUID, duplicate row, or ambiguous result is a `preserve`, never a guessed add.
An unidentified live Watchlist row also blocks new adds until a fresh exact
collection can exclude a duplicate. Future-dated generations are not fresh and
cannot authorize destination writes.

The worker selects regular seasons only: Season 1 for an unstarted Scrob-list
show; otherwise Scrob Next Up's season, or the next aired numbered season after
the latest fully watched season. Its selected season must have its own current
Poland provider observation. `unknown` and `stale` block a new Sonarr action;
only `confirmed_unavailable` permits a Sonarr add/monitor/search.

For Plex Watchlist, use the approved complete desired-state formula exactly:

```text
desired Plex Watchlist = L union ((W union C) intersect A)
```

`W` is the dedicated Scrob list, `C` is Scrob Next Up, `L` is the configured
live Plex TV library, and `A` is any regular season available on a configured
owned PL provider. Any available regular season is enough for Plex eligibility;
specials never count. This any-season Plex rule does not change Sonarr's
selected-season rule. Provider uncertainty preserves an existing exact Plex
row and blocks a new add. A row outside the complete desired set is removable
only through the bounded report-first workflow and exact identity checks.
One fresh effective-apply run attempts at most 50 Plex mutations, including at
most 25 removals, with additions first and positive TVDB order inside each
action class. A successful applied batch returns exit code `4`; a partial
action failure returns `2`. Either state requires complete source and
destination recollection before another batch. Apply mode is never final
convergence: after the last batch, disable per-run apply and require a final
report-only run whose decisions contain only `keep`, `skip`, and `preserve`.

Every report-only, adoption, and apply run holds one 20-minute renewable SQLite
run lease across collection, planning, policy, execution, reporting, and run
state. SQLite atomically acquires, renews, reclaims only an expired row, and
releases only the exact per-run owner plus cryptographic token. Boundary clients
are constructed only after acquisition. Renewal happens after collection,
before execution, immediately before every external mutation, and before every
state effect. The action audit and any ownership addition or removal are one
guarded atomic audit-and-ownership transaction that first re-verifies the exact
unexpired owner and token. A concurrent invocation exits blocked with
`tv_run_lease_unavailable`; it emits only the redacted controlled report and
does not construct boundary clients, collect sources, call destinations, or
create normal run/action state. If a running process loses its lease, it stops
all remaining work without persisting success, closes only the run associated
with its owner and token, emits `tv_run_lease_lost`, and requires a complete
recollection before any later apply.

If a destination call returns success but the guarded completed audit and
ownership effect cannot be persisted, stop immediately with
`uncertain_effect`. Do not downgrade it to a failed action, infer ownership, or
execute another mutation. Exit code `4` requires a full recollection before the
next supervised decision. A pre-effect boundary failure may receive a guarded
failed audit and continue only while policy and the exact lease remain valid.
Expired reclaim marks `lease_lost` only for a claim whose run was still running;
completed run state is not rewritten. Expected initial contention preserves the
existing TV heartbeat rather than replacing the healthy owner's shared-health
evidence.

Review each report for the normalized identity outcome, L/W/C flags, exact
current Plex presence, aggregate availability, selected-season provider state,
planned action/reason, execution status, redacted stable errors, and
planned-action, reason, and execution-status counts. Evidence exists for every
backend show and relevant live-only or opaque Plex row, including explicit
Sonarr keep/skip/preserve no-ops. Reports use a unique non-secret report ID with
microsecond timestamp plus random nonce and publish JSON and Markdown by atomic
replace. They never contain titles, credentials, raw payloads, or lease tokens.

# Reversible destination rollout (Historical)

The prior reversible-destination stages remain historical evidence. Do not
resume them until Scrob cutover has passed the migration, source-fingerprint,
schema-v3, report-only, and human-review gates. Then perform each stage only
after the previous stage's redacted report has been reviewed by a human. Run
these commands on the deployment host from the clean, exact-SHA checkout. The
examples update protected host configuration without printing a credential;
retain every history and cleanup setting above as `false` throughout.

Set the shared Compose variables once for the commands below:

```bash
cd /opt/watchlist-prod/repository
export WATCHLIST_CONFIG_DIR=/opt/watchlist-prod/config
export WATCHLIST_DATA_DIR=/opt/watchlist-prod/data
export WATCHLIST_RELEASE="$(cat /opt/watchlist-prod/state/last-successful.sha)"
```

## 1. Deploy Disabled

Leave `TV_SYNC_ENABLED=false` in `/opt/watchlist-prod/config/worker.env`,
deploy the exact-SHA release, and verify the movie workflow remains healthy.
Do not record this as an enabled TV stage.

```bash
sudo systemctl start watchlist-deploy.service
sudo systemctl status watchlist-deploy.service --no-pager
docker inspect --format '{{.State.Health.Status}}' watchlist-prod-worker
```

## 2. Report-Only Collection

In the protected `worker.env`, set `TV_SYNC_ENABLED=true`, retain
`TV_SYNC_APPLY=false` and `TV_SYNC_ADOPT_EXISTING_DESTINATIONS=false`, then
recreate the worker and run one explicit report-only pass:

```bash
docker compose -f deploy/production/compose.yaml up -d --no-build --force-recreate movie-sync-worker
docker compose -f deploy/production/compose.yaml exec -T movie-sync-worker \
  python sync_tv.py --once --report-dir /app/data/reports
ls -lt /opt/watchlist-prod/data/worker/reports
```

Review the newest JSON and Markdown reports before any configuration change.
They must show one generation ID, redacted counts and stable reasons, exact
identity outcomes, selected seasons, provider states, action counts, and no
collection/policy blocker other than `tv_apply_disabled`. A blocked, stale, or
uncertain plan is not eligible for the next stage.

## 3. Supervised Adoption

This stage records origin only and executes no Sonarr or Plex mutation; every
normal add, monitor, search, or Watchlist action is skipped. After approving the
report-only plan, set both
`TV_SYNC_APPLY=true` and `TV_SYNC_ADOPT_EXISTING_DESTINATIONS=true` in the
protected `worker.env`, recreate the worker, then make one supervised request:

```bash
docker compose -f deploy/production/compose.yaml up -d --no-build --force-recreate movie-sync-worker
docker compose -f deploy/production/compose.yaml exec -T movie-sync-worker \
  python sync_tv.py --once --apply --report-dir /app/data/reports
```

Review the resulting report and SQLite audit before proceeding. Each adopted
exact Sonarr row must be recorded with `manual` origin. Stop if an identity,
provider, collection, threshold, or policy blocker appears.

## 4. Supervised Reversible Apply And Convergence

After adoption review, set `TV_SYNC_ADOPT_EXISTING_DESTINATIONS=false` while
keeping `TV_SYNC_ENABLED=true` and `TV_SYNC_APPLY=true`. Recreate the worker,
run one supervised apply, and review its destination outcomes:

```bash
docker compose -f deploy/production/compose.yaml up -d --no-build --force-recreate movie-sync-worker
docker compose -f deploy/production/compose.yaml exec -T movie-sync-worker \
  python sync_tv.py --once --apply --report-dir /app/data/reports
```

Only after this review passes, recollect every source and destination. Run
another supervised `--apply` batch only when that fresh report still contains
approved mutations; review every batch before continuing. After the last
batch, set `TV_SYNC_APPLY=false` and run `sync_tv.py --once` without `--apply`.
Require `converged=true` and only `keep`, `skip`, or `preserve` decisions in
that final report-only result. If either condition fails, investigate from the
fresh collection rather than replaying an old plan.

# Historical Trakt Device Authorization And Key-Ring Recovery

This section is retained only for a prior-release rollback and migration
evidence. The v3 runtime returns `410` with
`code=trakt_integration_retired` from all three former Trakt routes and does not
mount or consume a key ring. Do not start a Trakt device authorization while
the current hold is active. Never put a
device/user code, access/refresh token, client secret, protected ciphertext,
sync key, Plex token, or connection string in a ticket, report, shell history,
or ledger.

For a prior release with an unreadable connection, preserve
`/opt/watchlist-prod/data/backend/data-protection-keys` for recovery and
audit. Do not delete it automatically: the prior release's own Compose and
configuration may remount it during the rollback window. Repository-wide
consumer inspection found no non-Trakt key-ring use, so it is not a current
deployment requirement.

Retain old keys through the rollback window. Only after explicit operator
acceptance and a final Mongo backup may the obsolete `trakt_connections`
collection and key-ring data be removed as separate supervised cleanup.

# TV Generation Retention Rollout

Complete this procedure before the first retention-enabled production
deployment. Atlas backups are currently inactive, so a restricted local logical
dump is a mandatory rollback artifact. Local implementation and CI must not
perform production cleanup. Retention may run in production only through the
fully validated, deployed backend described here, and only after the dump
succeeds. This procedure follows the official MongoDB
[`mongodump` reference](https://www.mongodb.com/docs/database-tools/mongodump/)
and
[`mongodump` behavior](https://www.mongodb.com/docs/database-tools/mongodump/mongodump-behavior/)
and
[`mongorestore` behavior](https://www.mongodb.com/docs/database-tools/mongorestore/mongorestore-behavior-access-usage/)
guidance. Use MongoDB Database Tools exactly `100.17.0`: the official
compatibility table lists that release as supporting MongoDB Server 8.0, and
MongoDB requires the same Database Tools release for dump and restore. The
commands below reject a different tools release. The credential-bearing URI is
supplied through a protected YAML `--config` file rather than process
arguments. The disposable restore image is pinned to MongoDB Server 8.0.28 by
immutable multi-platform digest; do not substitute a floating `mongo:8` tag.

## 1. Record The Pre-Quiescence Inventory

Before quiescing any writer, load the production URI from its protected source
without echoing it. Connect through a protected `mongosh` workflow that does
not place the credential-bearing URI in shell history or an evidence file,
select `watchlist`, and record the output of these read-only operations outside
Git:

```javascript
db.runCommand({ atlasSize: 1 })
db.tv_sync_manifests.countDocuments({})
db.tv_shows.countDocuments({})
db.tv_lifecycle_events.countDocuments({})
db.tv_sync_manifests.findOne(
  { _id: "published-tv", documentKind: "pointer" },
  { generationId: 1, publishedAt: 1 }
)
```

This pre-quiescence inventory is capacity and comparison evidence, not the
logical dump's coherence baseline. The record must contain total Atlas
data-plus-index usage, total document counts for all three TV collections
(including legacy and noncurrent rows), and the current published pointer. Do
not record the connection URI, credentials, token material, or raw show
content. Also record the exact current release from
`/opt/watchlist-prod/state/last-successful.sha`; this is the release that must
be restarted after the dump and the exact previous release for the later
retention deployment.

## 2. Create And Verify The Restricted Logical Dump

Atlas M0/shared deployments do not support `mongodump --oplog`. Writes during a
dump would therefore prevent a point-in-time snapshot. Stop every TV-generation
writer before the first collection dump and hold that quiescence through BSON
checks and the isolated restore verification. With no writer, the three
separate collection dumps form one coherent application snapshot.

Run the following as one guarded Bash procedure. It records the pointer through
the public read export before quiescence, stops the Compose `watchlist-api`
service from the production checkout, and requires an operator confirmation
that no other backend container, host process, scheduled/manual
`POST /api/sync/tv`, or `POST /api/sync/all` writer remains. The worker can
remain running because it cannot publish a MongoDB generation.

```bash
set -Eeuo pipefail

WATCHLIST_PRIOR_UMASK="$(umask)"
WATCHLIST_MONGO_CONFIG=""
WATCHLIST_MONGO_URI=""
WATCHLIST_BACKUP_DIR=""
WATCHLIST_RESTORE_CONTAINER=""
WATCHLIST_RESTORE_IMAGE="mongo:8.0.28-noble@sha256:277f9152905bd1f32d3ece4526e0f90906dc238f7133b24ede8446ac9740b76d"
WATCHLIST_PRE_QUIESCENCE_POINTER=""
WATCHLIST_QUIESCED_POINTER=""
WATCHLIST_QUIESCED_TV_SHOWS_TOTAL=""
WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL=""
WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL=""
WATCHLIST_SOURCE_METADATA_FILE=""
WATCHLIST_API_RESTARTED=0

watchlist_retention_cleanup() {
  local status="${1:-$?}"
  trap - EXIT INT TERM
  if [[ "$status" -ne 0 && "${WATCHLIST_API_RESTARTED:-0}" -eq 1 ]]; then
    docker compose -f deploy/production/compose.yaml \
      stop watchlist-api || true
  fi
  unset WATCHLIST_MONGO_URI
  if [[ -n "${WATCHLIST_MONGO_CONFIG:-}" ]]; then
    rm -f -- "$WATCHLIST_MONGO_CONFIG"
  fi
  if [[ -n "${WATCHLIST_RESTORE_CONTAINER:-}" ]]; then
    docker rm -f "$WATCHLIST_RESTORE_CONTAINER" >/dev/null 2>&1 || true
  fi
  if [[ -n "${WATCHLIST_PRIOR_UMASK:-}" ]]; then
    umask "$WATCHLIST_PRIOR_UMASK"
  fi
  unset WATCHLIST_MONGO_CONFIG WATCHLIST_BACKUP_DIR
  unset WATCHLIST_RESTORE_CONTAINER WATCHLIST_RESTORE_IMAGE
  unset WATCHLIST_PRIOR_UMASK WATCHLIST_PRE_QUIESCENCE_POINTER
  unset WATCHLIST_QUIESCED_POINTER WATCHLIST_SOURCE_METADATA_FILE
  unset WATCHLIST_QUIESCED_TV_SHOWS_TOTAL
  unset WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL
  unset WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL
  unset WATCHLIST_API_RESTARTED
  exit "$status"
}

trap 'watchlist_retention_cleanup $?' EXIT
trap 'watchlist_retention_cleanup 130' INT
trap 'watchlist_retention_cleanup 143' TERM

umask 077
cd /opt/watchlist-prod/repository
export WATCHLIST_CONFIG_DIR=/opt/watchlist-prod/config
export WATCHLIST_DATA_DIR=/opt/watchlist-prod/data
export WATCHLIST_RELEASE
WATCHLIST_RELEASE="$(
  tr -d '[:space:]' </opt/watchlist-prod/state/last-successful.sha
)"
[[ "$WATCHLIST_RELEASE" =~ ^[0-9a-f]{40}$ ]]

for command in bsondump chmod curl date docker install mktemp mongodump \
  mongosh python3 sleep tr; do
  command -v "$command" >/dev/null
done

require_database_tools_100_17_0() {
  "$1" --version | python3 -c '
import re
import sys

match = re.search(r"version:\s*v?([0-9]+\.[0-9]+\.[0-9]+)", sys.stdin.read())
if match is None or match.group(1) != "100.17.0":
    raise SystemExit("MongoDB Database Tools exactly 100.17.0 are required")
'
}
require_database_tools_100_17_0 mongodump
require_database_tools_100_17_0 bsondump

docker pull "$WATCHLIST_RESTORE_IMAGE" >/dev/null
docker run --rm --network none "$WATCHLIST_RESTORE_IMAGE" \
  mongorestore --version |
  python3 -c '
import re
import sys

match = re.search(r"version:\s*v?([0-9]+\.[0-9]+\.[0-9]+)", sys.stdin.read())
if match is None or match.group(1) != "100.17.0":
    raise SystemExit("pinned restore image must contain mongorestore 100.17.0")
'
docker run --rm --network none "$WATCHLIST_RESTORE_IMAGE" \
  mongod --version |
  python3 -c '
import re
import sys

match = re.search(r"db version v([0-9]+\.[0-9]+\.[0-9]+)", sys.stdin.read())
if match is None or match.group(1) != "8.0.28":
    raise SystemExit("pinned restore image must contain MongoDB Server 8.0.28")
'

WATCHLIST_PRE_QUIESCENCE_POINTER="$(
  curl -fsS http://127.0.0.1:5000/api/export/tv/sync-state |
    python3 -c '
import json
import sys

value = json.load(sys.stdin).get("generationId")
if not isinstance(value, str) or not value:
    raise SystemExit("published generationId is missing")
print(value)
'
)"
printf 'Pre-quiescence published generation: %s\n' \
  "$WATCHLIST_PRE_QUIESCENCE_POINTER"

docker compose -f deploy/production/compose.yaml stop watchlist-api
[[ -z "$(
  docker compose -f deploy/production/compose.yaml \
    ps --status running -q watchlist-api
)" ]]
docker ps --format '{{.Names}} {{.Image}}'
read -rp \
  'Type QUIESCED after confirming no other backend or manual TV writer: ' \
  WATCHLIST_WRITER_CONFIRMATION
[[ "$WATCHLIST_WRITER_CONFIRMATION" == "QUIESCED" ]]
unset WATCHLIST_WRITER_CONFIRMATION

WATCHLIST_BACKUP_DIR="$(
  printf '/opt/watchlist-prod/backups/tv-retention-%s' \
    "$(date -u +%Y%m%dT%H%M%SZ)"
)"
install -d -m 0700 "$WATCHLIST_BACKUP_DIR"
WATCHLIST_MONGO_CONFIG="$(
  mktemp /opt/watchlist-prod/config/mongodump-tv-retention.XXXXXX.yml
)"
chmod 0600 "$WATCHLIST_MONGO_CONFIG"

read -rsp 'MongoDB URI: ' WATCHLIST_MONGO_URI
printf '\n'
[[ -n "$WATCHLIST_MONGO_URI" ]]
printf '%s' "$WATCHLIST_MONGO_URI" |
  python3 -c '
import json
import sys

sys.stdout.write("uri: " + json.dumps(sys.stdin.read()) + "\n")
' >"$WATCHLIST_MONGO_CONFIG"

WATCHLIST_SOURCE_METADATA_FILE="$WATCHLIST_BACKUP_DIR/source-metadata.json"
WATCHLIST_MONGO_URI="$WATCHLIST_MONGO_URI" \
  mongosh --nodb --quiet --eval '
const client = new Mongo(process.env.WATCHLIST_MONGO_URI);
const admin = client.getDB("admin");
const source = client.getDB("watchlist");
const buildInfo = admin.runCommand({ buildInfo: 1 });
if (buildInfo.ok !== 1 || !Array.isArray(buildInfo.versionArray)) {
  throw new Error("source build information is unavailable");
}
const serverMajor = buildInfo.versionArray[0];
if (serverMajor !== 8) {
  throw new Error("source MongoDB major version must be 8");
}
const pointer = source.tv_sync_manifests.findOne({
  _id: "published-tv",
  documentKind: "pointer"
});
if (!pointer || typeof pointer.generationId !== "string" ||
    pointer.generationId.length === 0) {
  throw new Error("quiesced published pointer is missing or invalid");
}
print(JSON.stringify({
  serverVersion: buildInfo.version,
  generationId: pointer.generationId,
  tvShowsTotal: source.tv_shows.countDocuments({}),
  tvSyncManifestsTotal: source.tv_sync_manifests.countDocuments({}),
  tvLifecycleEventsTotal: source.tv_lifecycle_events.countDocuments({}),
  manifestCount: source.tv_sync_manifests.countDocuments({
    documentKind: "manifest"
  }),
  generationRowCount: source.tv_shows.countDocuments({
    documentKind: "generation"
  }),
  lifecycleEventCount: source.tv_lifecycle_events.countDocuments({})
}));
client.close();
' >"$WATCHLIST_SOURCE_METADATA_FILE"
chmod 0600 "$WATCHLIST_SOURCE_METADATA_FILE"
{
  printf '%s\n' 'databaseToolsVersion=100.17.0'
  printf 'restoreImage=%s\n' "$WATCHLIST_RESTORE_IMAGE"
} >"$WATCHLIST_BACKUP_DIR/toolchain.txt"
chmod 0600 "$WATCHLIST_BACKUP_DIR/toolchain.txt"
WATCHLIST_QUIESCED_POINTER="$(
  python3 -c '
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    value = json.load(source).get("generationId")
if not isinstance(value, str) or not value:
    raise SystemExit("quiesced published generationId is missing")
print(value)
' "$WATCHLIST_SOURCE_METADATA_FILE"
)"
IFS=$'\t' read -r \
  WATCHLIST_QUIESCED_TV_SHOWS_TOTAL \
  WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL \
  WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL < <(
    python3 -c '
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    metadata = json.load(source)
keys = (
    "tvShowsTotal",
    "tvSyncManifestsTotal",
    "tvLifecycleEventsTotal",
)
values = []
for key in keys:
    value = metadata.get(key)
    if not isinstance(value, int) or isinstance(value, bool) or value < 0:
        raise SystemExit(f"{key} must be a nonnegative integer")
    values.append(str(value))
print("\t".join(values))
' "$WATCHLIST_SOURCE_METADATA_FILE"
  )
unset WATCHLIST_MONGO_URI
printf 'Quiesced published generation: %s\n' "$WATCHLIST_QUIESCED_POINTER"
printf 'Quiesced total documents (shows/manifests/events): %s/%s/%s\n' \
  "$WATCHLIST_QUIESCED_TV_SHOWS_TOTAL" \
  "$WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL" \
  "$WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL"
if [[ "$WATCHLIST_PRE_QUIESCENCE_POINTER" != \
      "$WATCHLIST_QUIESCED_POINTER" ]]; then
  printf 'Pointer advanced while quiescing; dump baseline is: %s\n' \
    "$WATCHLIST_QUIESCED_POINTER"
fi

mongodump --config="$WATCHLIST_MONGO_CONFIG" \
  --db=watchlist --collection=tv_shows --out="$WATCHLIST_BACKUP_DIR"
mongodump --config="$WATCHLIST_MONGO_CONFIG" \
  --db=watchlist --collection=tv_sync_manifests --out="$WATCHLIST_BACKUP_DIR"
mongodump --config="$WATCHLIST_MONGO_CONFIG" \
  --db=watchlist --collection=tv_lifecycle_events --out="$WATCHLIST_BACKUP_DIR"

for collection in tv_shows tv_sync_manifests tv_lifecycle_events; do
  bson_file="$WATCHLIST_BACKUP_DIR/watchlist/$collection.bson"
  metadata_file="$WATCHLIST_BACKUP_DIR/watchlist/$collection.metadata.json"
  [[ -f "$bson_file" ]]
  [[ -s "$metadata_file" ]]
  bsondump --quiet "$bson_file" >/dev/null
done

WATCHLIST_RESTORE_CONTAINER="watchlist-tv-retention-restore-$$"
docker run -d --rm \
  --name "$WATCHLIST_RESTORE_CONTAINER" \
  --network none \
  --tmpfs /data/db:size=512m,mode=0700 \
  --tmpfs /restore:size=512m,mode=0700 \
  "$WATCHLIST_RESTORE_IMAGE" >/dev/null

for attempt in {1..60}; do
  if docker exec "$WATCHLIST_RESTORE_CONTAINER" \
    mongosh --quiet --eval 'quit(db.runCommand({ ping: 1 }).ok ? 0 : 1)' \
    >/dev/null 2>&1; then
    break
  fi
  [[ "$attempt" -lt 60 ]]
  sleep 1
done

docker cp "$WATCHLIST_BACKUP_DIR/watchlist/." \
  "$WATCHLIST_RESTORE_CONTAINER:/restore/watchlist"
docker exec "$WATCHLIST_RESTORE_CONTAINER" \
  mongorestore --stopOnError \
  --nsFrom='watchlist.*' --nsTo='watchlist_retention_restore.*' \
  /restore

docker exec \
  --env WATCHLIST_QUIESCED_POINTER="$WATCHLIST_QUIESCED_POINTER" \
  --env WATCHLIST_QUIESCED_TV_SHOWS_TOTAL="$WATCHLIST_QUIESCED_TV_SHOWS_TOTAL" \
  --env WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL="$WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL" \
  --env WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL="$WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL" \
  "$WATCHLIST_RESTORE_CONTAINER" \
  mongosh --quiet watchlist_retention_restore --eval '
const targetBuildInfo = db.adminCommand({ buildInfo: 1 });
const targetFcvResult = db.adminCommand({
  getParameter: 1,
  featureCompatibilityVersion: 1
});
if (targetBuildInfo.ok !== 1 ||
    !Array.isArray(targetBuildInfo.versionArray) ||
    targetBuildInfo.versionArray[0] !== 8 ||
    targetFcvResult.ok !== 1 ||
    targetFcvResult.featureCompatibilityVersion?.version !== "8.0") {
  throw new Error("restore target MongoDB major and FCV must both be 8.0");
}
function requireExpectedTotal(label, environmentName) {
  const raw = process.env[environmentName];
  if (typeof raw !== "string" || !/^(0|[1-9][0-9]*)$/.test(raw)) {
    throw new Error(label + " source total is missing or invalid");
  }
  const value = Number(raw);
  if (!Number.isSafeInteger(value)) {
    throw new Error(label + " source total exceeds the exact integer range");
  }
  return value;
}
const restoredTotals = {
  tvShows: db.tv_shows.countDocuments({}),
  tvSyncManifests: db.tv_sync_manifests.countDocuments({}),
  tvLifecycleEvents: db.tv_lifecycle_events.countDocuments({})
};
const expectedTotals = {
  tvShows: requireExpectedTotal(
    "tv_shows",
    "WATCHLIST_QUIESCED_TV_SHOWS_TOTAL"
  ),
  tvSyncManifests: requireExpectedTotal(
    "tv_sync_manifests",
    "WATCHLIST_QUIESCED_TV_SYNC_MANIFESTS_TOTAL"
  ),
  tvLifecycleEvents: requireExpectedTotal(
    "tv_lifecycle_events",
    "WATCHLIST_QUIESCED_TV_LIFECYCLE_EVENTS_TOTAL"
  )
};
for (const collection of Object.keys(expectedTotals)) {
  if (restoredTotals[collection] !== expectedTotals[collection]) {
    throw new Error(collection + " restored total does not match source");
  }
}
const expectedGenerationId = process.env.WATCHLIST_QUIESCED_POINTER;
if (typeof expectedGenerationId !== "string" ||
    expectedGenerationId.length === 0) {
  throw new Error("quiesced published generation is missing");
}
const pointer = db.tv_sync_manifests.findOne({
  _id: "published-tv",
  documentKind: "pointer"
});
if (!pointer || typeof pointer.generationId !== "string" ||
    pointer.generationId.length === 0) {
  throw new Error("published pointer is missing or invalid");
}
if (pointer.generationId !== expectedGenerationId) {
  throw new Error("dump pointer does not match the quiesced baseline");
}
if (typeof pointer.manifestId !== "string" ||
    pointer.manifestId !== "generation:" + pointer.generationId) {
  throw new Error("published pointer manifest reference is invalid");
}
const manifest = db.tv_sync_manifests.findOne({
  _id: pointer.manifestId,
  documentKind: "manifest",
  generationId: pointer.generationId
});
if (!manifest) {
  throw new Error("published pointer has no referenced manifest");
}
function requireNonnegativeInteger(label, value) {
  if (!Number.isInteger(value) || value < 0) {
    throw new Error(label + " must be a nonnegative integer");
  }
}
requireNonnegativeInteger("pointer showCount", pointer.showCount);
requireNonnegativeInteger(
  "pointer lifecycleEventCount",
  pointer.lifecycleEventCount
);
requireNonnegativeInteger("manifest showCount", manifest.showCount);
requireNonnegativeInteger(
  "manifest lifecycleEventCount",
  manifest.lifecycleEventCount
);
if (pointer.showCount !== manifest.showCount ||
    pointer.lifecycleEventCount !== manifest.lifecycleEventCount) {
  throw new Error("pointer and manifest counts do not match");
}
const showCount = db.tv_shows.countDocuments({
  documentKind: "generation",
  generationId: pointer.generationId
});
if (showCount !== pointer.showCount) {
  throw new Error("generation show rows do not match the recorded count");
}
const lifecycleEventCount = db.tv_lifecycle_events.countDocuments({
  generationId: pointer.generationId
});
if (lifecycleEventCount !== pointer.lifecycleEventCount) {
  throw new Error("lifecycle-event rows do not match the recorded count");
}
printjson({
  generationId: pointer.generationId,
  restoredTotals: restoredTotals,
  showCount: showCount,
  lifecycleEventCount: lifecycleEventCount
});
'

docker rm -f "$WATCHLIST_RESTORE_CONTAINER" >/dev/null
WATCHLIST_RESTORE_CONTAINER=""

printf 'Verified dump pointer matched quiesced baseline: %s\n' \
  "$WATCHLIST_QUIESCED_POINTER"

WATCHLIST_API_RESTARTED=1
docker compose -f deploy/production/compose.yaml \
  up -d --no-build --no-deps watchlist-api
for attempt in {1..60}; do
  if curl -fsS http://127.0.0.1:5000/healthz >/dev/null; then
    break
  fi
  [[ "$attempt" -lt 60 ]]
  sleep 1
done
WATCHLIST_API_RESTARTED=0

printf 'Verified same-release API health after restart: %s\n' \
  "$WATCHLIST_RELEASE"
printf 'Restricted verified dump: %s\n' "$WATCHLIST_BACKUP_DIR"
```

The disposable MongoDB has `--network none`, publishes no host port, and has no
route to production or any unrelated container. The dump is copied into its
private `/restore` tmpfs, `mongorestore` runs inside that container, and
namespace remapping restores into `watchlist_retention_restore`. The pinned
server image and its bundled `mongorestore` are checked before quiescence;
the source server's major version is checked and recorded after quiescence, and
the running restore target's major version and FCV are checked before data
assertions. Before dumping, the guarded procedure records exact whole-collection
totals for `tv_shows`, `tv_sync_manifests`, and `tv_lifecycle_events` while all
writers are quiesced. The isolated restore must match each source total exactly,
including legacy and noncurrent documents; zero is valid only when that
collection's quiesced source total was zero. These total-count checks are
independent of the semantic assertions, which still require the restored
pointer to match the quiesced baseline, require its referenced manifest,
require pointer and manifest counts to be nonnegative integers and equal, and
require the actual current-generation show and lifecycle-event rows to match
those recorded counts. The API remains stopped until every isolated assertion
succeeds; removing the container also destroys the private database and copied
restore tmpfs.

Because the guarded procedure uses `set -Eeuo pipefail`, any failed dump,
BSON existence check, nonempty metadata-file check, `bsondump`, source
compatibility check, restore, or assertion exits immediately. A valid empty
collection may produce a zero-byte BSON file, so BSON must exist (`-f`) while
its metadata must be nonempty (`-s`). The trap clears the URI, deletes the
temporary credential config, removes the disposable container (including its
private tmpfs artifacts), and restores the prior `umask`. It deliberately does
not restart `watchlist-api` after a dump or isolated-validation failure. After
validation, the restart flag is armed before the same release is started; any
startup or health failure re-quiesces the API before cleanup returns the
original failure status. A healthy restart does not assert an unchanged pointer
because hosted activity can legitimately publish a later generation. Keep
writers quiesced after failure, preserve the restricted evidence, determine
whether a safe retry is possible, and escalate rather than resuming
automatically.

## 3. Deploy The Validated Release

Deploy only a release that passed the complete gate in
[Validation](validation.md). Do not run a production cleanup from a local
worktree or manually invoke repository deletion logic. The first production
retention execution must be the tested backend's mandatory pre-sync pass.
Immediately before deployment, record outside Git the exact previous release
SHA already captured from `last-successful.sha`, the candidate SHA, the
restricted dump path, and proof that the dump pointer matched the quiesced dump
baseline while writers were quiesced. Do not use a branch name,
moving tag, or image name without its 40-character SHA as rollback authority.

## 4. Run One Protected TV Sync

Invoke one authenticated `POST /api/sync/tv`. Verify that it succeeds, that the
published pointer advances to its returned generation ID, and then inspect TV
browse, one detail response, public sync status, and the schema-v3 export. A
schema-v2 current pointer is a `503` stop condition, not a compatibility input:

```bash
curl -fsS -X POST -H "X-Watchlist-Sync-Key: $SYNC_KEY" http://127.0.0.1:5000/api/sync/tv
curl -fsS "http://127.0.0.1:5000/api/watchlist?collection=tv"
curl -fsS "http://127.0.0.1:5000/api/watchlist/<id>"
curl -fsS http://127.0.0.1:5000/api/sync/status
curl -fsS http://127.0.0.1:5000/api/export/tv/sync-state
```

Keep private browse/detail/export content local; operational evidence needs only
redacted counts, timestamps, stable codes, and non-secret generation IDs.
Publish-last tests prove that readers retain the previous generation until the
single pointer advance. Do not claim that exact transition as a sequential
production observation: an operator cannot observe both sides atomically
through separate HTTP reads.

## 5. Verify Retention Invariants

After successful cleanup, confirm there are no more than 48 generation
manifests, including current. The current generation and pointer must survive.
No noncurrent valid manifest may be older than the inclusive seven-day bound
when cleanup completed successfully. Confirm malformed or uncertain identities
and legacy `tv_shows` rows were preserved rather than coerced or deleted.

## 6. Observe Capacity And Cadence

Wait for Atlas metrics to refresh, run `db.runCommand({ atlasSize: 1 })` again,
and require total data-plus-index usage below 180 MiB. If this first
post-retention reading is **greater than or equal to 180 MiB**, the rollout is
incomplete: quiesce generation writers and escalate through the rollback
procedure below.

Observe the system for 24 hours. The expected baseline is approximately four
scheduled full generations from the six-hour interval, plus only genuine
activity-triggered full generations. Recheck the pointer, counts, retention
logs, read endpoints, and Atlas usage without recording private content. A
24-hour reading **greater than or equal to 180 MiB** is also a failed rollout;
quiesce writers and use the same rollback/escalation path.

## 7. Roll Back Safely

On any rollout failure, disable every external automation that holds the sync
key and stop `watchlist-api` before collecting further evidence. Stopping the
API is the only unconditional writer suppression: `TvSyncHostedService` is
always registered and there is no disable flag. Preserve the failed release
SHA, the pre-quiescence inventory, the quiesced dump pointer, current pointer
and counts, redacted retention logs, Atlas usage, and the restricted dump
outside Git. Do not include credentials or private show content.

After preserving evidence, use a rollback hold to recreate `watchlist-api`
from the exact previous image SHA recorded before deployment. The hold uses the
real `Trakt:ActivityPollInterval` option to delay the hosted service's first
poll for 24 hours, replaces the sync API key with an unshared random value so
manual mutation routes return `401`, and disables automatic container restart.
This is a bounded incident hold, not a scheduler-disable feature:

```bash
set -Eeuo pipefail

cd /opt/watchlist-prod/repository
export WATCHLIST_CONFIG_DIR=/opt/watchlist-prod/config
export WATCHLIST_DATA_DIR=/opt/watchlist-prod/data
export WATCHLIST_RELEASE="<recorded-previous-release-sha>"
[[ "$WATCHLIST_RELEASE" =~ ^[0-9a-f]{40}$ ]]

WATCHLIST_ROLLBACK_HOLD="$WATCHLIST_CONFIG_DIR/tv-retention-rollback-hold.yml"
[[ ! -e "$WATCHLIST_ROLLBACK_HOLD" ]]
umask 077
ROLLBACK_SYNC_KEY="$(
  python3 -c 'import secrets; print(secrets.token_urlsafe(48))'
)"
{
  printf '%s\n' 'services:' '  watchlist-api:' '    restart: "no"'
  printf '%s\n' '    environment:'
  printf '      Sync__ApiKey: "%s"\n' "$ROLLBACK_SYNC_KEY"
  printf '%s\n' '      Trakt__ActivityPollInterval: "1.00:00:00"'
} >"$WATCHLIST_ROLLBACK_HOLD"
chmod 0600 "$WATCHLIST_ROLLBACK_HOLD"
unset ROLLBACK_SYNC_KEY

rollback_hold_failure() {
  local status="${1:-$?}"
  trap - EXIT INT TERM
  docker compose -f deploy/production/compose.yaml \
    -f "$WATCHLIST_ROLLBACK_HOLD" stop watchlist-api || true
  rm -f -- "$WATCHLIST_ROLLBACK_HOLD"
  exit "$status"
}
trap 'rollback_hold_failure $?' EXIT
trap 'rollback_hold_failure 130' INT
trap 'rollback_hold_failure 143' TERM

docker compose -f deploy/production/compose.yaml stop watchlist-api
docker image inspect "watchlist-api:$WATCHLIST_RELEASE" >/dev/null
docker compose -f deploy/production/compose.yaml \
  -f "$WATCHLIST_ROLLBACK_HOLD" \
  up -d --no-build --no-deps --force-recreate watchlist-api
[[ "$(
  docker inspect --format '{{.HostConfig.RestartPolicy.Name}}' \
    watchlist-prod-api
)" == "no" ]]
[[ "$(
  docker exec watchlist-prod-api \
    printenv Trakt__ActivityPollInterval
)" == "1.00:00:00" ]]
curl -fsS http://127.0.0.1:5000/healthz
curl -fsS "http://127.0.0.1:5000/api/watchlist?collection=tv"
curl -fsS http://127.0.0.1:5000/api/sync/status
curl -fsS http://127.0.0.1:5000/api/export/tv/sync-state

trap - EXIT INT TERM
printf '%s\n' \
  'Rollback hold is active; keep its protected override file in place.'
```

Do not issue a sync POST or distribute the hold key. Validate the published
pointer and all read endpoints against the preserved evidence, inspect
redacted logs, and finish the incident decision within 24 hours. A process
restart resets the 24-hour first-poll delay but does not authorize extending
the hold indefinitely. If the previous binary or its reads are unhealthy, stop
`watchlist-api`, leave every caller disabled, and escalate; do not let Compose
restart it automatically. A binary rollback cannot undo successful or
partially completed retention deletes.

Only after an operator explicitly accepts the preserved data state may normal
hosted scheduling and the original protected sync key be restored. Stop the
held container first, delete the protected override, recreate from the base
Compose file, and monitor at least the first two five-minute hosted-service
poll opportunities. If a pointer change lacks a corresponding successful
redacted sync record, or any retention/read invariant fails, immediately stop
`watchlist-api` and return to incident escalation. Keep all external sync
callers disabled until the monitoring loop succeeds:

```bash
set -Eeuo pipefail

cd /opt/watchlist-prod/repository
export WATCHLIST_CONFIG_DIR=/opt/watchlist-prod/config
export WATCHLIST_DATA_DIR=/opt/watchlist-prod/data
export WATCHLIST_RELEASE="<recorded-previous-release-sha>"
[[ "$WATCHLIST_RELEASE" =~ ^[0-9a-f]{40}$ ]]
WATCHLIST_ROLLBACK_HOLD="$WATCHLIST_CONFIG_DIR/tv-retention-rollback-hold.yml"
[[ -f "$WATCHLIST_ROLLBACK_HOLD" ]]

normal_schedule_failure() {
  local status="${1:-$?}"
  trap - EXIT INT TERM
  docker compose -f deploy/production/compose.yaml \
    stop watchlist-api || true
  exit "$status"
}
trap 'normal_schedule_failure $?' EXIT
trap 'normal_schedule_failure 130' INT
trap 'normal_schedule_failure 143' TERM

docker compose -f deploy/production/compose.yaml \
  -f "$WATCHLIST_ROLLBACK_HOLD" stop watchlist-api
rm -f -- "$WATCHLIST_ROLLBACK_HOLD"
docker compose -f deploy/production/compose.yaml \
  up -d --no-build --no-deps --force-recreate watchlist-api
curl -fsS http://127.0.0.1:5000/healthz
for opportunity in 1 2; do
  sleep 310
  curl -fsS http://127.0.0.1:5000/healthz >/dev/null
  docker logs --since 6m watchlist-prod-api
  curl -fsS http://127.0.0.1:5000/api/export/tv/sync-state >/dev/null
done

trap - EXIT INT TERM
printf '%s\n' \
  'Normal hosted schedule survived two observed poll opportunities.'
```

Validate the dump in the disposable isolated database first, as required
above. Restoring any dump to production requires explicit supervised
authorization and a separate approved incident command. Never improvise a
`mongorestore`, use `--drop`, or overwrite production collections during this
rollout procedure.

At every stage, `deleteMany` against production, TTL conversion, index drop,
and `compact` are prohibited. Do not use an Atlas UI bulk delete or an
equivalent script. Production retention is authorized only through the tested
deployed backend after the restricted dump has been created and verified.

# Evidence

For each actual stage, record only commands, redacted response metadata,
generation ID, timestamps, counts, stable reason codes, report status, and
destination outcome totals in the [TV Integration Rollout](../reports/tv_integration_rollout.md).
Do not claim deployment, adoption, apply, or convergence from local or CI
output. A successful destination rollout does not authorize any history,
cleanup, library, or file operation.

# Links

- [Export Endpoints](../apis/export_endpoints.md)
- [TV Sync Read Model](../architecture/tv_sync_read_model.md)
- [Scrob TV Source Replacement](../superpowers/specs/2026-08-05-scrob-tv-source-replacement-design.md)
- [Scrob TV Source Implementation Plan](../superpowers/plans/2026-08-05-scrob-tv-source-replacement.md)
- [Homelab CD](homelab_cd.md)
