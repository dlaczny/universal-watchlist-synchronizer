#!/usr/bin/env python3
"""Reject unsafe tracked runtime configuration for the Scrob TV rollout.

The check intentionally reports only a stable rule code and a path: a failure
must never echo a credential, URI, media title, or other tracked content.
"""

from __future__ import annotations

from pathlib import Path
import re
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]
RUNTIME_PREFIXES = (".github/", "backend/src/", "deploy/", "scripts/", "workers/")
CONFIG_SUFFIXES = (".env", ".example", ".json", ".yaml", ".yml")
DESTRUCTIVE_GATES = (
    "TRAKT_HISTORY_SYNC_APPLY",
    "TV_SYNC_APPLY",
    "TV_SYNC_ADOPT_EXISTING_DESTINATIONS",
    "TV_SYNC_ALLOW_SEASON_FILE_DELETION",
    "TV_SYNC_ALLOW_TERMINAL_SERIES_DELETION",
    "TV_SYNC_ALLOW_NO_RECYCLE_BIN_DELETE",
)
MONGO_USERINFO_PATTERN = re.compile(r"mongodb(?:\+srv)?://[^\s/@]+:[^\s/@]+@", re.IGNORECASE)
SENSITIVE_SETTING_PATTERN = re.compile(
    r'(?im)^\s*"?(?:ApiKey|ClientSecret|Password|SyncKey)"?\s*[:=]\s*"?[^"\s]+',
)


def tracked_files() -> list[Path]:
    result = subprocess.run(
        ["git", "ls-files", "-z"],
        cwd=ROOT,
        capture_output=True,
        check=True,
    )
    return [Path(path.decode("utf-8")) for path in result.stdout.split(b"\0") if path]


def is_runtime_path(path: Path) -> bool:
    return path.as_posix().startswith(RUNTIME_PREFIXES)


def is_config_path(path: Path) -> bool:
    name = path.name
    return name.endswith(CONFIG_SUFFIXES) or name in {"Dockerfile", "compose.yaml", "compose.yml"}


def read_text(path: Path) -> str | None:
    try:
        return (ROOT / path).read_text(encoding="utf-8")
    except UnicodeDecodeError:
        return None


def destructive_gate_enabled(content: str) -> bool:
    gate_pattern = re.compile(rf"^\s*(?:{'|'.join(DESTRUCTIVE_GATES)})\s*[:=]\s*(.*?)\s*$", re.IGNORECASE)
    interpolation_pattern = re.compile(r"^\$\{[^}:]+:-(true|1|yes)\}$", re.IGNORECASE)
    for line in content.splitlines():
        match = gate_pattern.match(line)
        if match is None:
            continue
        value = match.group(1).split("#", 1)[0].strip().strip("\"'").lower()
        if value in {"true", "1", "yes"} or interpolation_pattern.fullmatch(value):
            return True
    return False


def violations() -> list[str]:
    found: list[str] = []
    for path in tracked_files():
        path_text = path.as_posix()
        if "fixtures" in path.parts and any(
            part.lower() in {"media", "private"} for part in path.parts
        ):
            found.append(f"private_media_fixture:{path_text}")
        if not is_runtime_path(path):
            continue

        content = read_text(path)
        if content is None:
            continue
        mutable_scrob_image = "ghcr.io/ellite/scrob" + ":latest"
        if mutable_scrob_image in content:
            found.append(f"mutable_scrob_image:{path_text}")
        if destructive_gate_enabled(content):
            found.append(f"destructive_tv_gate:{path_text}")
        if MONGO_USERINFO_PATTERN.search(content):
            found.append(f"mongo_uri_with_credentials:{path_text}")
        if is_config_path(path) and SENSITIVE_SETTING_PATTERN.search(content):
            found.append(f"committed_runtime_secret:{path_text}")
    return found


def main() -> int:
    found = violations()
    if not found:
        return 0
    for violation in found:
        print(violation, file=sys.stderr)
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
