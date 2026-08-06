#!/usr/bin/env bash
set -Eeuo pipefail

umask 077

readonly SCROB_ENV_FILE="/opt/watchlist-prod/scrob/scrob.env"
readonly COMPOSE_FILE="/opt/watchlist-prod/repository/deploy/scrob/compose.yaml"
readonly BACKEND_HEALTH_URL="http://127.0.0.1:5000/healthz"
readonly SCROB_CONTAINER="watchlist-scrob"
readonly SCROB_IMAGE="ghcr.io/ellite/scrob:1.52.1-omnibus@sha256:9c62a92d2952ff53445f9b95c785d9ecb9dd628698f4398667359129d9eeb0dd"
readonly LOCK_FILE="/opt/watchlist-prod/scrob.lock"
readonly MIN_CPU_COUNT="1"
readonly MIN_TOTAL_MEMORY_MIB="1800"
readonly MIN_AVAILABLE_MEMORY_MIB="1024"
readonly MAX_MEMORY_PRESSURE_AVG10="1.00"
readonly MIN_FREE_DISK_MIB="4096"
readonly HEALTH_ATTEMPTS="60"
readonly HEALTH_SLEEP_SECONDS="5"

accepted=false
lock_acquired=false
local_docker_verified=false
temporary_directory=""
docker_root=""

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

is_expected_scrob_container() {
  local identity
  identity="$(
    docker inspect \
      --format '{{.Config.Image}}|{{ index .Config.Labels "com.docker.compose.project" }}|{{ index .Config.Labels "com.docker.compose.service" }}' \
      "$SCROB_CONTAINER" 2>/dev/null || true
  )"
  [[ "$identity" == "$SCROB_IMAGE|watchlist-scrob|scrob" ]]
}

json_string() {
  python3 -c '
import json
import sys

try:
    value = json.load(sys.stdin)
except (json.JSONDecodeError, TypeError) as error:
    raise SystemExit(f"invalid Docker JSON: {error}")
if not isinstance(value, str):
    raise SystemExit("Docker JSON value is not a string")
print(value)
'
}

require_local_docker() {
  local context endpoint configured_host root_json
  configured_host="${DOCKER_HOST:-}"
  if [[ -n "$configured_host" && ! "$configured_host" =~ ^unix:///[^[:space:]]+$ ]]; then
    fail "A local Docker endpoint is required."
  fi

  context="$(docker context show)"
  [[ -n "$context" && ! "$context" =~ [[:space:]] ]] \
    || fail "The active Docker context is invalid."
  endpoint="$(
    docker context inspect "$context" \
      --format '{{json .Endpoints.docker.Host}}' |
      json_string
  )"
  [[ "$endpoint" =~ ^unix:///[^[:space:]]+$ ]] \
    || fail "A local Docker endpoint is required."

  root_json="$(docker info --format '{{json .DockerRootDir}}')"
  docker_root="$(printf '%s\n' "$root_json" | json_string)"
  [[ "$docker_root" == /* && -d "$docker_root" ]] \
    || fail "Docker data-root is missing or invalid."
  local_docker_verified=true
}

leave_dark() {
  local running
  if ! docker inspect "$SCROB_CONTAINER" >/dev/null 2>&1; then
    return 0
  fi
  is_expected_scrob_container || {
    printf 'ERROR: Refusing to stop a container with an unexpected Scrob identity.\n' >&2
    return 1
  }
  if ! compose stop scrob >/dev/null 2>&1; then
    docker stop "$SCROB_CONTAINER" >/dev/null 2>&1 || return 1
  fi
  running="$(
    docker inspect --format '{{.State.Running}}' \
      "$SCROB_CONTAINER" 2>/dev/null || true
  )"
  [[ "$running" == "false" ]] || {
    printf 'ERROR: Scrob is still running after the darkening attempt.\n' >&2
    return 1
  }
}

handle_exit() {
  local status="$?" dark_status=0 cleanup_status=0 should_dark=false
  trap - EXIT INT TERM
  set +e
  if [[ "$lock_acquired" == "true" && "$local_docker_verified" == "true" \
    && ("$status" -ne 0 || "$accepted" != "true") ]]; then
    should_dark=true
    leave_dark || dark_status="$?"
  fi
  if [[ -n "$temporary_directory" && -d "$temporary_directory" ]]; then
    rm -rf -- "$temporary_directory" || cleanup_status="$?"
  fi
  if [[ "$cleanup_status" -ne 0 && "$should_dark" == "false" \
    && "$lock_acquired" == "true" && "$local_docker_verified" == "true" ]]; then
    leave_dark || dark_status="$?"
  fi
  if [[ "$dark_status" -ne 0 ]]; then
    printf 'ERROR: Deployment failed and Scrob could not be left dark.\n' >&2
    status=1
  fi
  if [[ "$cleanup_status" -ne 0 ]]; then
    printf 'ERROR: Protected deployment temporary files could not be removed.\n' >&2
    status=1
  fi
  exit "$status"
}

trap handle_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

for command in awk curl df docker flock grep mktemp nproc python3 rm sha256sum stat; do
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

require_local_docker
compose config --quiet

temporary_directory="$(mktemp -d)"
pre_api_body="$temporary_directory/api-health-before"
post_api_body="$temporary_directory/api-health-after"

cpu_count="$(nproc)"
memory_total_mib="$(
  awk '/^MemTotal:/ { print int($2 / 1024) }' /proc/meminfo
)"
memory_available_mib="$(
  awk '/^MemAvailable:/ { print int($2 / 1024) }' /proc/meminfo
)"
memory_pressure_avg10="$(
  awk '
    /^some / {
      for (field = 1; field <= NF; field++) {
        if ($field ~ /^avg10=/) {
          split($field, parts, "=")
          print parts[2]
          exit
        }
      }
    }
  ' /proc/pressure/memory
)"
free_disk_mib="$(df -Pm "$docker_root" | awk 'NR == 2 { print $4 }')"
pre_api_code="$(
  curl -sS --max-time 5 --output "$pre_api_body" \
    --write-out '%{http_code}' "$BACKEND_HEALTH_URL" || true
)"
pre_api_sha256="$(sha256sum "$pre_api_body" 2>/dev/null | awk '{ print $1 }')"

printf 'cpuCount=%s\n' "$cpu_count"
printf 'memoryTotalMiB=%s\n' "$memory_total_mib"
printf 'memoryAvailableMiB=%s\n' "$memory_available_mib"
printf 'memoryPressureAvg10=%s\n' "$memory_pressure_avg10"
printf 'freeDiskMiB=%s\n' "$free_disk_mib"
printf 'apiHealthCode=%s\n' "$pre_api_code"
printf 'apiHealthSha256=%s\n' "$pre_api_sha256"

[[ "$cpu_count" =~ ^[0-9]+$ && "$cpu_count" -ge "$MIN_CPU_COUNT" ]] \
  || fail "CPU gate failed; Scrob remains dark."
[[ "$memory_total_mib" =~ ^[0-9]+$ \
  && "$memory_total_mib" -ge "$MIN_TOTAL_MEMORY_MIB" ]] \
  || fail "Total-memory gate failed; Scrob remains dark."
[[ "$memory_available_mib" =~ ^[0-9]+$ \
  && "$memory_available_mib" -ge "$MIN_AVAILABLE_MEMORY_MIB" ]] \
  || fail "Available-memory gate failed; Scrob remains dark."
[[ "$memory_pressure_avg10" =~ ^[0-9]+([.][0-9]+)?$ ]] \
  || fail "Memory-pressure observation is invalid; Scrob remains dark."
awk -v actual="$memory_pressure_avg10" -v maximum="$MAX_MEMORY_PRESSURE_AVG10" \
  'BEGIN { exit !(actual <= maximum) }' \
  || fail "Memory-pressure gate failed; Scrob remains dark."
[[ "$free_disk_mib" =~ ^[0-9]+$ && "$free_disk_mib" -ge "$MIN_FREE_DISK_MIB" ]] \
  || fail "Docker data-root free-disk gate failed; Scrob remains dark."
[[ "$pre_api_code" =~ ^2[0-9][0-9]$ && "$pre_api_sha256" =~ ^[0-9a-f]{64}$ ]] \
  || fail "API health gate failed; Scrob remains dark."

compose up -d --no-deps scrob >/dev/null

scrob_healthy=false
for ((attempt = 1; attempt <= HEALTH_ATTEMPTS; attempt++)); do
  container_id="$(compose ps -q scrob)"
  scrob_health="$(
    docker inspect \
      --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}missing{{end}}' \
      "$container_id" 2>/dev/null || true
  )"
  if [[ "$scrob_health" == "healthy" ]]; then
    scrob_healthy=true
    break
  fi
  sleep "$HEALTH_SLEEP_SECONDS"
done
[[ "$scrob_healthy" == "true" ]] || fail "Scrob health gate failed."

post_memory_available_mib="$(
  awk '/^MemAvailable:/ { print int($2 / 1024) }' /proc/meminfo
)"
post_memory_pressure_avg10="$(
  awk '
    /^some / {
      for (field = 1; field <= NF; field++) {
        if ($field ~ /^avg10=/) {
          split($field, parts, "=")
          print parts[2]
          exit
        }
      }
    }
  ' /proc/pressure/memory
)"
post_free_disk_mib="$(df -Pm "$docker_root" | awk 'NR == 2 { print $4 }')"
post_api_code="$(
  curl -sS --max-time 5 --output "$post_api_body" \
    --write-out '%{http_code}' "$BACKEND_HEALTH_URL" || true
)"
post_api_sha256="$(sha256sum "$post_api_body" 2>/dev/null | awk '{ print $1 }')"

[[ "$post_memory_available_mib" =~ ^[0-9]+$ \
  && "$post_memory_available_mib" -ge "$MIN_AVAILABLE_MEMORY_MIB" ]] \
  || fail "Post-start available-memory gate failed."
[[ "$post_memory_pressure_avg10" =~ ^[0-9]+([.][0-9]+)?$ ]] \
  || fail "Post-start memory-pressure observation is invalid."
awk -v actual="$post_memory_pressure_avg10" -v maximum="$MAX_MEMORY_PRESSURE_AVG10" \
  'BEGIN { exit !(actual <= maximum) }' \
  || fail "Post-start memory-pressure gate failed."
[[ "$post_free_disk_mib" =~ ^[0-9]+$ \
  && "$post_free_disk_mib" -ge "$MIN_FREE_DISK_MIB" ]] \
  || fail "Post-start Docker data-root free-disk gate failed."
[[ "$post_api_code" == "$pre_api_code" \
  && "$post_api_sha256" == "$pre_api_sha256" ]] \
  || fail "API health changed after starting Scrob."

printf 'postMemoryAvailableMiB=%s\n' "$post_memory_available_mib"
printf 'postMemoryPressureAvg10=%s\n' "$post_memory_pressure_avg10"
printf 'postFreeDiskMiB=%s\n' "$post_free_disk_mib"
printf 'scrobHealth=healthy\n'
printf 'apiHealthUnchanged=true\n'
accepted=true
