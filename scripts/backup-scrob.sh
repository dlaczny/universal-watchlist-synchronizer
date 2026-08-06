#!/usr/bin/env bash
set -Eeuo pipefail

umask 077

readonly SCROB_IMAGE="ghcr.io/ellite/scrob:1.52.1-omnibus@sha256:9c62a92d2952ff53445f9b95c785d9ecb9dd628698f4398667359129d9eeb0dd"
readonly SCROB_ENV_FILE="/opt/watchlist-prod/scrob/scrob.env"
readonly COMPOSE_FILE="/opt/watchlist-prod/repository/deploy/scrob/compose.yaml"
readonly BACKUP_ROOT="/opt/watchlist-prod/backups/scrob"
readonly SCROB_CONTAINER="watchlist-scrob"
readonly LOCK_FILE="/opt/watchlist-prod/scrob.lock"
readonly HEALTH_ATTEMPTS="60"
readonly HEALTH_SLEEP_SECONDS="5"

writers_quiesced=false
lock_acquired=false
approved_container_id=""
container_temporary_directory_created=false
container_temporary_directory="/tmp/watchlist-scrob-backup-$$"
backup_directory=""
manifest_temporary_path=""

fail() {
  printf 'ERROR: %s\n' "$*" >&2
  return 1
}

compose() {
  docker compose \
    --project-name watchlist-scrob \
    --env-file "$SCROB_ENV_FILE" \
    -f "$COMPOSE_FILE" \
    "$@"
}

validate_scrob_env() {
  local line key value numeric secret_seen=false puid_seen=false pgid_seen=false
  while IFS= read -r line || [[ -n "$line" ]]; do
    line="${line%$'\r'}"
    [[ "$line" =~ ^[[:space:]]*(#|$) ]] && continue
    [[ "$line" =~ ^([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]] \
      || fail "Scrob environment file contains a malformed line."
    key="${BASH_REMATCH[1]}"
    value="${BASH_REMATCH[2]}"
    case "$key" in
      SECRET_KEY)
        [[ "$secret_seen" == "false" && "$value" =~ ^[0-9a-f]{64}$ ]] \
          || fail "SECRET_KEY must be one unique 64-character lowercase hex value."
        secret_seen=true
        ;;
      PUID)
        [[ "$puid_seen" == "false" && "$value" =~ ^[0-9]+$ ]] \
          || fail "PUID must be one unique positive numeric value."
        numeric=$((10#$value))
        ((numeric >= 1 && numeric <= 65535)) \
          || fail "PUID is outside the approved numeric range."
        puid_seen=true
        ;;
      PGID)
        [[ "$pgid_seen" == "false" && "$value" =~ ^[0-9]+$ ]] \
          || fail "PGID must be one unique positive numeric value."
        numeric=$((10#$value))
        ((numeric >= 1 && numeric <= 65535)) \
          || fail "PGID is outside the approved numeric range."
        pgid_seen=true
        ;;
      *)
        fail "Scrob environment file contains an unapproved key."
        ;;
    esac
  done <"$SCROB_ENV_FILE"
  [[ "$secret_seen" == "true" && "$puid_seen" == "true" && "$pgid_seen" == "true" ]] \
    || fail "Scrob environment file is missing a required key."
}

validate_approved_container() {
  local running_image compose_identity
  [[ "$approved_container_id" =~ ^[0-9a-f]{64}$ ]] || return 1
  running_image="$(
    docker inspect \
      --format '{{.Config.Image}}' \
      "$approved_container_id" 2>/dev/null
  )" || return 1
  [[ "$running_image" == "$SCROB_IMAGE" ]] || return 1
  compose_identity="$(
    docker inspect \
      --format '{{ index .Config.Labels "com.docker.compose.project" }}|{{ index .Config.Labels "com.docker.compose.service" }}' \
      "$approved_container_id" 2>/dev/null
  )" || return 1
  [[ "$compose_identity" == "watchlist-scrob|scrob" ]]
}

docker_exec_approved() {
  validate_approved_container \
    || fail "Approved Scrob container identity changed during backup."
  docker exec "$approved_container_id" "$@"
}

docker_cp_from_approved() {
  local source_path="$1" destination_path="$2"
  validate_approved_container \
    || fail "Approved Scrob container identity changed during backup."
  docker cp \
    "$approved_container_id:$source_path" \
    "$destination_path"
}

wait_for_scrob_health() {
  local attempt health
  for ((attempt = 1; attempt <= HEALTH_ATTEMPTS; attempt++)); do
    validate_approved_container || return 1
    health="$(
      docker inspect \
        --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}missing{{end}}' \
        "$approved_container_id" 2>/dev/null || true
    )"
    if [[ "$health" == "healthy" ]]; then
      return 0
    fi
    sleep "$HEALTH_SLEEP_SECONDS"
  done
  return 1
}

resume_writes() {
  if [[ "$writers_quiesced" == "true" ]]; then
    docker_exec_approved \
      supervisorctl start backend frontend >/dev/null || return 1
    wait_for_scrob_health || return 1
    writers_quiesced=false
  fi
}

handle_exit() {
  local status="$?" restart_status=0 cleanup_status=0
  trap - EXIT INT TERM
  set +e
  if [[ "$writers_quiesced" == "true" ]]; then
    resume_writes || restart_status="$?"
  fi
  if [[ "$container_temporary_directory_created" == "true" \
    && "$lock_acquired" == "true" \
    && "$container_temporary_directory" =~ ^/tmp/watchlist-scrob-backup-[0-9]+$ ]]; then
    if validate_approved_container; then
      docker exec "$approved_container_id" \
        rm -rf -- "$container_temporary_directory" >/dev/null 2>&1 \
        || cleanup_status="$?"
    else
      cleanup_status=1
    fi
  fi
  if [[ -n "$manifest_temporary_path" \
    && "$manifest_temporary_path" == "$backup_directory/.manifest.txt.$$" \
    && -f "$manifest_temporary_path" ]]; then
    rm -f -- "$manifest_temporary_path" || cleanup_status=1
  fi
  if [[ "$restart_status" -ne 0 ]]; then
    printf 'ERROR: Scrob writers did not recover after backup.\n' >&2
    status=1
  fi
  if [[ "$cleanup_status" -ne 0 ]]; then
    printf 'ERROR: Scrob backup temporary data could not be safely removed.\n' >&2
    status=1
  fi
  exit "$status"
}

trap handle_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

for command in awk chmod date docker flock grep mkdir mv rm sha256sum sleep stat tr; do
  command -v "$command" >/dev/null || fail "Required command is unavailable: $command"
done

[[ -f "$COMPOSE_FILE" ]] || fail "Missing Scrob Compose file: $COMPOSE_FILE"
[[ -f "$SCROB_ENV_FILE" && ! -L "$SCROB_ENV_FILE" ]] \
  || fail "Missing regular Scrob environment file: $SCROB_ENV_FILE"
[[ "$(stat -c '%a' "$SCROB_ENV_FILE")" == "600" ]] \
  || fail "Scrob environment file must have mode 0600."
validate_scrob_env
export SCROB_ENV_FILE
exec 9>"$LOCK_FILE"
flock -n 9 || fail "Another Scrob lifecycle operation is already running."
lock_acquired=true
compose config --quiet
approved_container_id="$(compose ps -q scrob)"
[[ "$approved_container_id" =~ ^[0-9a-f]{64}$ ]] \
  || fail "Compose did not return one immutable Scrob container ID."
validate_approved_container \
  || fail "Running Scrob container does not have the approved Compose identity."
wait_for_scrob_health || fail "Scrob is not healthy; backup did not start."
[[ "$container_temporary_directory" =~ ^/tmp/watchlist-scrob-backup-[0-9]+$ ]] \
  || fail "Container backup path is unsafe."

backup_id="$(date -u +%Y%m%dT%H%M%SZ)-$$"
backup_directory="$BACKUP_ROOT/$backup_id"
[[ ! -e "$backup_directory" ]] || fail "Backup path already exists."
mkdir -p "$BACKUP_ROOT"
mkdir -m 0700 "$backup_directory"

docker_exec_approved \
  mkdir -m 0700 "$container_temporary_directory"
container_temporary_directory_created=true

writers_quiesced=true
docker_exec_approved \
  supervisorctl stop backend frontend >/dev/null
docker_exec_approved \
  supervisorctl status postgres |
  grep -q 'RUNNING'

read -r -d '' count_sql <<'SQL' || true
CREATE TEMP TABLE watchlist_scrob_backup_counts(row_count bigint);
DO $counts$
DECLARE
  item record;
  exact_count bigint;
BEGIN
  FOR item IN
    SELECT schemaname, tablename
    FROM pg_catalog.pg_tables
    WHERE schemaname = 'public'
    ORDER BY tablename
  LOOP
    EXECUTE format(
      'SELECT count(*) FROM %I.%I',
      item.schemaname,
      item.tablename
    ) INTO exact_count;
    INSERT INTO watchlist_scrob_backup_counts VALUES (exact_count);
  END LOOP;
END
$counts$;
SELECT count(*)::text || '|' || COALESCE(sum(row_count), 0)::text
FROM watchlist_scrob_backup_counts;
SQL

database_counts="$(
  docker_exec_approved \
    psql -h 127.0.0.1 -U scrob -d scrob \
      --quiet --tuples-only --no-align \
      --command "$count_sql" |
    tr -d '[:space:]'
)"
[[ "$database_counts" =~ ^[0-9]+\|[0-9]+$ ]] \
  || fail "Database counts were not numeric."
table_count="${database_counts%%|*}"
row_count="${database_counts##*|}"

docker_exec_approved \
  pg_dump -h 127.0.0.1 -U scrob -d scrob \
    --format=custom --no-owner --no-acl \
    --file="$container_temporary_directory/scrob-postgres.dump"
docker_exec_approved \
  tar --create --gzip \
    --file="$container_temporary_directory/scrob-app-data.tar.gz" \
    --directory=/app/backend/data .
app_file_count="$(
  docker_exec_approved \
    sh -c 'find /app/backend/data -type f | wc -l' |
    tr -d '[:space:]'
)"
[[ "$app_file_count" =~ ^[0-9]+$ ]] || fail "App-data count was not numeric."

postgres_path="$backup_directory/scrob-postgres.dump"
app_data_path="$backup_directory/scrob-app-data.tar.gz"
manifest_path="$backup_directory/manifest.txt"
manifest_temporary_path="$backup_directory/.manifest.txt.$$"
[[ ! -e "$manifest_path" && ! -e "$manifest_temporary_path" ]] \
  || fail "Backup manifest path already exists."
docker_cp_from_approved \
  "$container_temporary_directory/scrob-postgres.dump" \
  "$postgres_path" >/dev/null
docker_cp_from_approved \
  "$container_temporary_directory/scrob-app-data.tar.gz" \
  "$app_data_path" >/dev/null
[[ -s "$postgres_path" && -s "$app_data_path" ]] \
  || fail "Backup artifacts must be nonempty."

postgres_sha256="$(sha256sum "$postgres_path" | awk '{ print $1 }')"
app_data_sha256="$(sha256sum "$app_data_path" | awk '{ print $1 }')"
postgres_size_bytes="$(stat -c '%s' "$postgres_path")"
app_data_size_bytes="$(stat -c '%s' "$app_data_path")"

{
  printf 'formatVersion=1\n'
  printf 'image=%s\n' "$SCROB_IMAGE"
  printf 'postgresFile=scrob-postgres.dump\n'
  printf 'postgresSha256=%s\n' "$postgres_sha256"
  printf 'postgresSizeBytes=%s\n' "$postgres_size_bytes"
  printf 'appDataFile=scrob-app-data.tar.gz\n'
  printf 'appDataSha256=%s\n' "$app_data_sha256"
  printf 'appDataSizeBytes=%s\n' "$app_data_size_bytes"
  printf 'tableCount=%s\n' "$table_count"
  printf 'rowCount=%s\n' "$row_count"
  printf 'appFileCount=%s\n' "$app_file_count"
} >"$manifest_temporary_path"
chmod 0600 "$manifest_temporary_path" "$postgres_path" "$app_data_path"
mv -- "$manifest_temporary_path" "$manifest_path"
manifest_temporary_path=""

resume_writes || fail "Scrob writers did not recover after backup."
docker_exec_approved \
  rm -rf -- "$container_temporary_directory" >/dev/null
container_temporary_directory_created=false

printf 'backupPath=%s\n' "$backup_directory"
printf 'manifestPath=%s\n' "$manifest_path"
printf 'postgresPath=%s\n' "$postgres_path"
printf 'postgresSha256=%s\n' "$postgres_sha256"
printf 'postgresSizeBytes=%s\n' "$postgres_size_bytes"
printf 'appDataPath=%s\n' "$app_data_path"
printf 'appDataSha256=%s\n' "$app_data_sha256"
printf 'appDataSizeBytes=%s\n' "$app_data_size_bytes"
printf 'tableCount=%s\n' "$table_count"
printf 'rowCount=%s\n' "$row_count"
printf 'appFileCount=%s\n' "$app_file_count"
