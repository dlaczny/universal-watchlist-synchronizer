#!/usr/bin/env bash
set -Eeuo pipefail

umask 077

readonly SCROB_IMAGE="ghcr.io/ellite/scrob:1.52.1-omnibus@sha256:9c62a92d2952ff53445f9b95c785d9ecb9dd628698f4398667359129d9eeb0dd"
readonly SCROB_ENV_FILE="/opt/watchlist-prod/scrob/scrob.env"
readonly LOCK_FILE="/opt/watchlist-prod/scrob.lock"
readonly HEALTH_ATTEMPTS="60"
readonly HEALTH_SLEEP_SECONDS="5"
readonly RESTORE_LABEL="io.watchlist.scrob.restore"

backup_directory="${1:-}"
restore_id="$(date -u +%Y%m%dT%H%M%SZ)-$$"
restore_prefix="watchlist-scrob-restore-$restore_id"
temporary_container="$restore_prefix-service"
temporary_app_volume="$restore_prefix-app-data"
temporary_postgres_volume="$restore_prefix-postgres-data"
temporary_network="$restore_prefix-network"
container_created=false
app_volume_created=false
postgres_volume_created=false
network_created=false

fail() {
  printf 'ERROR: %s\n' "$*" >&2
  return 1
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

validate_resource_names() {
  [[ "$restore_prefix" =~ ^watchlist-scrob-restore-[0-9]{8}T[0-9]{6}Z-[0-9]+$ ]]
  [[ "$temporary_container" == "$restore_prefix-service" ]]
  [[ "$temporary_app_volume" == "$restore_prefix-app-data" ]]
  [[ "$temporary_postgres_volume" == "$restore_prefix-postgres-data" ]]
  [[ "$temporary_network" == "$restore_prefix-network" ]]
}

container_has_restore_label() {
  [[ "$(
    docker inspect \
      --format '{{ index .Config.Labels "io.watchlist.scrob.restore" }}' \
      "$temporary_container" 2>/dev/null || true
  )" == "$restore_prefix" ]]
}

volume_has_restore_label() {
  local volume_name="$1"
  [[ "$(
    docker volume inspect \
      --format '{{ index .Labels "io.watchlist.scrob.restore" }}' \
      "$volume_name" 2>/dev/null || true
  )" == "$restore_prefix" ]]
}

network_has_restore_label() {
  [[ "$(
    docker network inspect \
      --format '{{.Internal}}|{{ index .Labels "io.watchlist.scrob.restore" }}' \
      "$temporary_network" 2>/dev/null || true
  )" == "true|$restore_prefix" ]]
}

cleanup_restore_resources() {
  local cleanup_status=0
  validate_resource_names || {
    printf 'ERROR: Refusing cleanup because temporary resource names are unsafe.\n' >&2
    return 1
  }

  if [[ "$container_created" == "true" ]]; then
    if container_has_restore_label; then
      docker rm -f "$temporary_container" >/dev/null || cleanup_status="$?"
      container_created=false
    else
      printf 'ERROR: Refusing to remove an unlabeled restore container.\n' >&2
      cleanup_status=1
    fi
  fi

  if [[ "$network_created" == "true" ]]; then
    if network_has_restore_label; then
      docker network rm "$temporary_network" >/dev/null || cleanup_status="$?"
      network_created=false
    else
      printf 'ERROR: Refusing to remove an unverified restore network.\n' >&2
      cleanup_status=1
    fi
  fi

  if [[ "$app_volume_created" == "true" ]]; then
    if volume_has_restore_label "$temporary_app_volume"; then
      docker volume rm "$temporary_app_volume" >/dev/null || cleanup_status="$?"
      app_volume_created=false
    else
      printf 'ERROR: Refusing to remove an unlabeled app-data restore volume.\n' >&2
      cleanup_status=1
    fi
  fi

  if [[ "$postgres_volume_created" == "true" ]]; then
    if volume_has_restore_label "$temporary_postgres_volume"; then
      docker volume rm "$temporary_postgres_volume" >/dev/null || cleanup_status="$?"
      postgres_volume_created=false
    else
      printf 'ERROR: Refusing to remove an unlabeled PostgreSQL restore volume.\n' >&2
      cleanup_status=1
    fi
  fi

  return "$cleanup_status"
}

handle_exit() {
  local status="$?" cleanup_status=0
  trap - EXIT INT TERM
  cleanup_restore_resources || cleanup_status="$?"
  if [[ "$cleanup_status" -ne 0 ]]; then
    status="$cleanup_status"
  fi
  exit "$status"
}

manifest_value() {
  local key="$1" manifest="$2"
  awk -F= -v expected_key="$key" '
    $1 == expected_key {
      sub(/^[^=]*=/, "")
      print
      matches++
    }
    END {
      if (matches != 1) {
        exit 1
      }
    }
  ' "$manifest"
}

wait_for_restore_health() {
  local attempt health
  for ((attempt = 1; attempt <= HEALTH_ATTEMPTS; attempt++)); do
    health="$(
      docker inspect \
        --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}missing{{end}}' \
        "$temporary_container" 2>/dev/null || true
    )"
    if [[ "$health" == "healthy" ]]; then
      return 0
    fi
    sleep "$HEALTH_SLEEP_SECONDS"
  done
  return 1
}

trap handle_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

for command in awk date docker flock sha256sum sleep stat tar tr; do
  command -v "$command" >/dev/null || fail "Required command is unavailable: $command"
done

[[ "$#" -eq 1 ]] || fail "Usage: restore-scrob-backup.sh BACKUP_DIRECTORY"
[[ -d "$backup_directory" && ! -L "$backup_directory" ]] \
  || fail "Backup directory must be a regular directory."
[[ -f "$SCROB_ENV_FILE" && ! -L "$SCROB_ENV_FILE" ]] \
  || fail "Missing regular Scrob environment file: $SCROB_ENV_FILE"
[[ "$(stat -c '%a' "$SCROB_ENV_FILE")" == "600" ]] \
  || fail "Scrob environment file must have mode 0600."
validate_scrob_env
validate_resource_names || fail "Temporary restore resource names are unsafe."
exec 9>"$LOCK_FILE"
flock -n 9 || fail "Another Scrob lifecycle operation is already running."
docker image inspect "$SCROB_IMAGE" >/dev/null

manifest_path="$backup_directory/manifest.txt"
[[ -f "$manifest_path" && ! -L "$manifest_path" ]] \
  || fail "Backup manifest is missing."
[[ "$(manifest_value formatVersion "$manifest_path")" == "1" ]] \
  || fail "Backup manifest version is unsupported."
[[ "$(manifest_value image "$manifest_path")" == "$SCROB_IMAGE" ]] \
  || fail "Backup image does not match the approved immutable image."

postgres_file="$(manifest_value postgresFile "$manifest_path")"
app_data_file="$(manifest_value appDataFile "$manifest_path")"
[[ "$postgres_file" == "scrob-postgres.dump" ]] \
  || fail "PostgreSQL backup filename is invalid."
[[ "$app_data_file" == "scrob-app-data.tar.gz" ]] \
  || fail "App-data backup filename is invalid."
postgres_path="$backup_directory/$postgres_file"
app_data_path="$backup_directory/$app_data_file"
[[ -f "$postgres_path" && ! -L "$postgres_path" && -s "$postgres_path" ]] \
  || fail "PostgreSQL backup artifact is invalid."
[[ -f "$app_data_path" && ! -L "$app_data_path" && -s "$app_data_path" ]] \
  || fail "App-data backup artifact is invalid."

expected_postgres_sha256="$(manifest_value postgresSha256 "$manifest_path")"
expected_app_data_sha256="$(manifest_value appDataSha256 "$manifest_path")"
expected_postgres_size="$(manifest_value postgresSizeBytes "$manifest_path")"
expected_app_data_size="$(manifest_value appDataSizeBytes "$manifest_path")"
expected_table_count="$(manifest_value tableCount "$manifest_path")"
expected_row_count="$(manifest_value rowCount "$manifest_path")"
expected_app_file_count="$(manifest_value appFileCount "$manifest_path")"

[[ "$expected_postgres_sha256" =~ ^[0-9a-f]{64}$ ]] \
  || fail "PostgreSQL checksum is invalid."
[[ "$expected_app_data_sha256" =~ ^[0-9a-f]{64}$ ]] \
  || fail "App-data checksum is invalid."
for count in \
  "$expected_postgres_size" \
  "$expected_app_data_size" \
  "$expected_table_count" \
  "$expected_row_count" \
  "$expected_app_file_count"; do
  [[ "$count" =~ ^[0-9]+$ ]] || fail "Backup manifest count is invalid."
done

[[ "$(sha256sum "$postgres_path" | awk '{ print $1 }')" \
  == "$expected_postgres_sha256" ]] \
  || fail "PostgreSQL checksum verification failed."
[[ "$(sha256sum "$app_data_path" | awk '{ print $1 }')" \
  == "$expected_app_data_sha256" ]] \
  || fail "App-data checksum verification failed."
[[ "$(stat -c '%s' "$postgres_path")" == "$expected_postgres_size" ]] \
  || fail "PostgreSQL size verification failed."
[[ "$(stat -c '%s' "$app_data_path")" == "$expected_app_data_size" ]] \
  || fail "App-data size verification failed."
tar --list --gzip --file="$app_data_path" |
  while IFS= read -r entry; do
    case "$entry" in
      /* | .. | ../* | */.. | */../*)
        fail "App-data archive contains an unsafe path."
        ;;
    esac
  done
docker run --rm --network none --entrypoint pg_restore \
  --volume "$backup_directory:/backup:ro" \
  "$SCROB_IMAGE" --list "/backup/$postgres_file" >/dev/null

docker network create \
  --driver bridge \
  --internal \
  --label "$RESTORE_LABEL=$restore_prefix" \
  "$temporary_network" >/dev/null
network_created=true
network_has_restore_label \
  || fail "Temporary restore network isolation or label verification failed."

docker volume create \
  --label "$RESTORE_LABEL=$restore_prefix" \
  "$temporary_app_volume" >/dev/null
app_volume_created=true
docker volume create \
  --label "$RESTORE_LABEL=$restore_prefix" \
  "$temporary_postgres_volume" >/dev/null
postgres_volume_created=true
volume_has_restore_label "$temporary_app_volume" \
  || fail "Temporary app-data volume label verification failed."
volume_has_restore_label "$temporary_postgres_volume" \
  || fail "Temporary PostgreSQL volume label verification failed."

docker run --rm --network none \
  --label "$RESTORE_LABEL=$restore_prefix" \
  --entrypoint /bin/tar \
  --volume "$temporary_app_volume:/restore" \
  --volume "$backup_directory:/backup:ro" \
  "$SCROB_IMAGE" \
  --extract --gzip --file="/backup/$app_data_file" --directory=/restore

docker run --detach \
  --name "$temporary_container" \
  --label "$RESTORE_LABEL=$restore_prefix" \
  --restart no \
  --network "$temporary_network" \
  --health-cmd \
    'python -c '\''import urllib.request; urllib.request.urlopen("http://127.0.0.1:7331/health", timeout=5).read(); urllib.request.urlopen("http://127.0.0.1:7330", timeout=5).read()'\''' \
  --health-interval 5s \
  --health-timeout 5s \
  --health-retries 12 \
  --health-start-period 60s \
  --cpus 1 \
  --memory 1200m \
  --env-file "$SCROB_ENV_FILE" \
  --env ENABLE_REGISTRATIONS=false \
  --env TZ=Europe/Warsaw \
  --publish "127.0.0.1::7330" \
  --volume "$temporary_app_volume:/app/backend/data" \
  --volume "$temporary_postgres_volume:/app/postgres/data" \
  "$SCROB_IMAGE" >/dev/null
container_created=true
container_has_restore_label \
  || fail "Temporary restore container label verification failed."
wait_for_restore_health || fail "Temporary Scrob did not become healthy."

docker exec "$temporary_container" \
  supervisorctl stop backend frontend >/dev/null
container_has_restore_label \
  || fail "Temporary restore container identity changed before database restore."
docker cp "$postgres_path" "$temporary_container:/tmp/scrob-postgres.dump" >/dev/null
docker exec "$temporary_container" \
  dropdb -h 127.0.0.1 -U scrob --if-exists scrob
docker exec "$temporary_container" \
  createdb -h 127.0.0.1 -U scrob scrob
docker exec "$temporary_container" \
  pg_restore -h 127.0.0.1 -U scrob -d scrob \
    --exit-on-error --no-owner --no-acl \
    /tmp/scrob-postgres.dump
docker exec "$temporary_container" \
  rm -f /tmp/scrob-postgres.dump

read -r -d '' count_sql <<'SQL' || true
CREATE TEMP TABLE watchlist_scrob_restore_counts(row_count bigint);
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
    INSERT INTO watchlist_scrob_restore_counts VALUES (exact_count);
  END LOOP;
END
$counts$;
SELECT count(*)::text || '|' || COALESCE(sum(row_count), 0)::text
FROM watchlist_scrob_restore_counts;
SQL

restored_counts="$(
  docker exec "$temporary_container" \
    psql -h 127.0.0.1 -U scrob -d scrob \
      --quiet --tuples-only --no-align \
      --command "$count_sql" |
    tr -d '[:space:]'
)"
[[ "$restored_counts" =~ ^[0-9]+\|[0-9]+$ ]] \
  || fail "Restored database counts were not numeric."
restored_table_count="${restored_counts%%|*}"
restored_row_count="${restored_counts##*|}"
[[ "$restored_table_count" == "$expected_table_count" ]] \
  || fail "Restored tableCount did not match the backup."
[[ "$restored_row_count" == "$expected_row_count" ]] \
  || fail "Restored rowCount did not match the backup."

docker exec "$temporary_container" \
  supervisorctl start backend frontend >/dev/null
wait_for_restore_health || fail "Restored temporary Scrob did not become healthy."

restored_app_file_count="$(
  docker exec "$temporary_container" \
    sh -c 'find /app/backend/data -type f | wc -l' |
    tr -d '[:space:]'
)"
[[ "$restored_app_file_count" == "$expected_app_file_count" ]] \
  || fail "Restored app-file count did not match the backup."

cleanup_restore_resources \
  || fail "Verified temporary restore resources could not be removed safely."

printf 'backupPath=%s\n' "$backup_directory"
printf 'postgresSha256=%s\n' "$expected_postgres_sha256"
printf 'postgresSizeBytes=%s\n' "$expected_postgres_size"
printf 'appDataSha256=%s\n' "$expected_app_data_sha256"
printf 'appDataSizeBytes=%s\n' "$expected_app_data_size"
printf 'tableCount=%s\n' "$restored_table_count"
printf 'rowCount=%s\n' "$restored_row_count"
printf 'appFileCount=%s\n' "$restored_app_file_count"
printf 'health=healthy\n'
