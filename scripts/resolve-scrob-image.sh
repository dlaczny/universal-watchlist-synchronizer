#!/usr/bin/env bash
set -Eeuo pipefail

readonly SCROB_REPOSITORY="ghcr.io/ellite/scrob"
readonly APPROVED_TAG="1.52.1-omnibus"

fail() {
  printf 'ERROR: %s\n' "$*" >&2
  exit 1
}

[[ "$#" -le 1 ]] || fail "Usage: resolve-scrob-image.sh [1.52.1-omnibus]"
requested_tag="${1:-$APPROVED_TAG}"
[[ "$requested_tag" == "$APPROVED_TAG" ]] \
  || fail "Only tag $APPROVED_TAG is approved."
command -v docker >/dev/null || fail "docker is required."
command -v python3 >/dev/null || fail "python3 is required."

manifest="$(
  docker buildx imagetools inspect \
    "$SCROB_REPOSITORY:$APPROVED_TAG" \
    --format '{{json .Manifest}}'
)"

digest="$(
  printf '%s\n' "$manifest" |
    python3 -c '
import json
import re
import sys

try:
    manifest = json.load(sys.stdin)
except (json.JSONDecodeError, TypeError) as error:
    raise SystemExit(f"Invalid manifest JSON: {error}")

allowed_media_types = {
    "application/vnd.oci.image.index.v1+json",
    "application/vnd.docker.distribution.manifest.list.v2+json",
}
if manifest.get("mediaType") not in allowed_media_types:
    raise SystemExit("The approved tag is not a multi-architecture manifest.")

platforms = {
    (item.get("platform") or {}).get("os", "") + "/"
    + (item.get("platform") or {}).get("architecture", "")
    for item in manifest.get("manifests", [])
    if isinstance(item, dict)
}
for required in ("linux/amd64", "linux/arm64"):
    if required not in platforms:
        raise SystemExit(f"The approved manifest has no {required} image.")

digest = manifest.get("digest")
if not isinstance(digest, str) or not re.fullmatch(r"sha256:[0-9a-f]{64}", digest):
    raise SystemExit("The approved manifest digest is missing or malformed.")
print(digest)
'
)"

printf '%s:%s@%s\n' "$SCROB_REPOSITORY" "$APPROVED_TAG" "$digest"
