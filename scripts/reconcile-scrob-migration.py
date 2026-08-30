#!/usr/bin/env python3
"""Reconcile a protected Scrob migration using only HMAC identity evidence."""

from __future__ import annotations

import argparse
import hashlib
import hmac
import io
import json
import os
import stat
import sys
import tempfile
import zipfile
from datetime import datetime, timezone
from pathlib import Path


PRIVATE_MODE = 0o600
MAX_ARCHIVE_BYTES = 128 * 1024 * 1024
MAX_EVIDENCE_BYTES = 64 * 1024 * 1024
MAX_ENV_BYTES = 64 * 1024
MAX_ZIP_ENTRY_BYTES = 100 * 1024 * 1024
MAX_ZIP_TOTAL_BYTES = 500 * 1024 * 1024
MAX_JSON_DEPTH = 64
MAX_JSON_ITEMS = 1_000_000
MAX_IDENTITIES = 500_000
MAX_HISTORY_ARCHIVE_MEMBERS = 500
EVIDENCE_KEYS = {"contractVersion", "listId", "membership", "history", "nextUp", "counts"}
COUNT_KEYS = {"membership", "history", "nextUp"}
HISTORY_KEYS = {"tmdbId", "seasonNumber", "episodeNumber", "watchedAt"}
NEXT_UP_KEYS = {"tmdbId", "tmdbEpisodeId", "seasonNumber", "episodeNumber"}


class MigrationError(Exception):
    """A stable, deliberately redacted migration failure."""


class ReconciliationMismatch(MigrationError):
    """A redacted mismatch whose report has already been published."""

    def __init__(self, report: dict[str, object]):
        super().__init__("reconciliation_mismatch")
        self.report = report


def _is_int(value: object) -> bool:
    return type(value) is int


def _is_private_mode(mode: int) -> bool:
    return stat.S_IMODE(mode) == (0o666 if os.name == "nt" else PRIVATE_MODE)


def _is_private_directory_mode(mode: int) -> bool:
    return stat.S_IMODE(mode) == 0o700


def _private_file_metadata_is_safe(metadata: os.stat_result) -> bool:
    return (
        stat.S_ISREG(metadata.st_mode)
        and not stat.S_ISLNK(metadata.st_mode)
        and metadata.st_nlink == 1
        and _is_private_mode(metadata.st_mode)
        and (not hasattr(os, "geteuid") or metadata.st_uid in {0, os.geteuid()})
    )


def _assert_private_regular_file(path: Path, *, prefix: str) -> os.stat_result:
    try:
        metadata = path.lstat()
    except OSError:
        raise MigrationError(f"{prefix}_file_unavailable") from None
    if not stat.S_ISREG(metadata.st_mode) or stat.S_ISLNK(metadata.st_mode) or metadata.st_nlink != 1:
        raise MigrationError(f"{prefix}_file_unsafe")
    if not _is_private_mode(metadata.st_mode):
        raise MigrationError(f"{prefix}_file_unprotected")
    if hasattr(os, "geteuid") and metadata.st_uid not in {0, os.geteuid()}:
        raise MigrationError(f"{prefix}_file_unsafe")
    return metadata


def _read_private_file(path: Path, *, prefix: str, maximum_bytes: int) -> bytes:
    before = _assert_private_regular_file(path, prefix=prefix)
    flags = os.O_RDONLY | getattr(os, "O_BINARY", 0) | getattr(os, "O_NOFOLLOW", 0)
    try:
        descriptor = os.open(path, flags)
    except OSError:
        raise MigrationError(f"{prefix}_file_unavailable") from None
    try:
        after = os.fstat(descriptor)
        if (
            (before.st_dev, before.st_ino) != (after.st_dev, after.st_ino)
            or not _private_file_metadata_is_safe(after)
        ):
            raise MigrationError(f"{prefix}_file_unsafe")
        chunks: list[bytes] = []
        total = 0
        while True:
            chunk = os.read(descriptor, min(1024 * 1024, maximum_bytes + 1 - total))
            if not chunk:
                break
            total += len(chunk)
            if total > maximum_bytes:
                raise MigrationError(f"{prefix}_file_oversize")
            chunks.append(chunk)
        return b"".join(chunks)
    finally:
        os.close(descriptor)


def _unique_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise MigrationError("json_duplicate_key")
        result[key] = value
    return result


def _reject_nonfinite(_: str) -> object:
    raise ValueError("nonfinite")


def _walk_json(value: object, depth: int = 0) -> int:
    if depth > MAX_JSON_DEPTH:
        raise MigrationError("json_too_complex")
    if isinstance(value, dict):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value.values())
    elif isinstance(value, list):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value)
    else:
        total = 1
    if total > MAX_JSON_ITEMS:
        raise MigrationError("json_too_complex")
    return total


def _parse_json(raw: bytes, *, code: str) -> object:
    try:
        value = json.loads(
            raw.decode("utf-8"),
            object_pairs_hook=_unique_object,
            parse_constant=_reject_nonfinite,
        )
        _walk_json(value)
        return value
    except Exception:
        raise MigrationError(code) from None


def _canonical_utc(value: object) -> str | None:
    if value is None:
        return None
    if not isinstance(value, str) or not value or len(value) > 64:
        raise MigrationError("evidence_invalid")
    source = value[:-1] + "+00:00" if value.endswith("Z") else value
    try:
        parsed = datetime.fromisoformat(source)
    except ValueError:
        raise MigrationError("evidence_invalid") from None
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise MigrationError("evidence_invalid")
    parsed = parsed.astimezone(timezone.utc)
    if parsed.microsecond:
        return parsed.isoformat(timespec="microseconds").replace("+00:00", "Z")
    return parsed.isoformat(timespec="seconds").replace("+00:00", "Z")


def _read_archive(path: Path) -> tuple[set[int], dict[tuple[int, int, int], str | None]]:
    content = _read_private_file(path, prefix="archive", maximum_bytes=MAX_ARCHIVE_BYTES)
    try:
        archive = zipfile.ZipFile(io.BytesIO(content))
        infos = archive.infolist()
    except (OSError, zipfile.BadZipFile):
        raise MigrationError("archive_invalid") from None
    names = [item.filename for item in infos]
    if len(names) != len(set(names)):
        raise MigrationError("archive_invalid")
    indexed_history: list[tuple[int, str]] = []
    for name in names:
        if not (name.startswith("watched-history-") and name.endswith(".json")):
            continue
        suffix = name[len("watched-history-"):-len(".json")]
        if (
            not suffix
            or len(suffix) > 6
            or not suffix.isascii()
            or not suffix.isdecimal()
            or suffix.startswith("0")
        ):
            raise MigrationError("archive_invalid")
        index = int(suffix)
        if index > MAX_HISTORY_ARCHIVE_MEMBERS:
            raise MigrationError("archive_invalid")
        indexed_history.append((index, name))
    history_names = [name for _, name in sorted(indexed_history)]
    expected_names = [f"watched-history-{index}.json" for index in range(1, len(history_names) + 1)]
    if (
        not history_names
        or history_names != expected_names
        or set(names) != {"user-profile.json", "lists-watchlist.json", *history_names}
    ):
        raise MigrationError("archive_invalid")
    total = 0

    def load(name: str) -> object:
        nonlocal total
        try:
            info = archive.getinfo(name)
            if info.is_dir() or info.file_size > MAX_ZIP_ENTRY_BYTES:
                raise MigrationError("archive_invalid")
            raw = archive.read(name)
        except Exception:
            raise MigrationError("archive_invalid") from None
        total += len(raw)
        if len(raw) > MAX_ZIP_ENTRY_BYTES or total > MAX_ZIP_TOTAL_BYTES:
            raise MigrationError("archive_invalid")
        return _parse_json(raw, code="archive_invalid")

    if load("user-profile.json") != {}:
        raise MigrationError("archive_invalid")
    membership_rows = load("lists-watchlist.json")
    if not isinstance(membership_rows, list) or len(membership_rows) > MAX_IDENTITIES:
        raise MigrationError("archive_invalid")
    membership: set[int] = set()
    for row in membership_rows:
        if not isinstance(row, dict) or set(row) != {"type", "show"} or row.get("type") != "show":
            raise MigrationError("archive_invalid")
        show = row.get("show")
        if not isinstance(show, dict) or set(show) != {"ids"}:
            raise MigrationError("archive_invalid")
        identities = show.get("ids")
        if not isinstance(identities, dict) or set(identities) != {"tmdb"}:
            raise MigrationError("archive_invalid")
        tmdb_id = identities.get("tmdb")
        if not _is_int(tmdb_id) or tmdb_id <= 0 or tmdb_id in membership:
            raise MigrationError("archive_invalid")
        membership.add(tmdb_id)

    history: dict[tuple[int, int, int], str | None] = {}
    for name in history_names:
        rows = load(name)
        if not isinstance(rows, list):
            raise MigrationError("archive_invalid")
        for row in rows:
            if not isinstance(row, dict) or set(row) != {"watched_at", "type", "episode", "show"}:
                raise MigrationError("archive_invalid")
            episode = row.get("episode")
            show = row.get("show")
            if row.get("type") != "episode" or not isinstance(episode, dict) or set(episode) != {"season", "number"}:
                raise MigrationError("archive_invalid")
            if not isinstance(show, dict) or set(show) != {"ids"} or not isinstance(show.get("ids"), dict):
                raise MigrationError("archive_invalid")
            if set(show["ids"]) != {"tmdb"}:
                raise MigrationError("archive_invalid")
            key = (show["ids"].get("tmdb"), episode.get("season"), episode.get("number"))
            if not all(_is_int(item) and item > 0 for item in key) or key in history:
                raise MigrationError("archive_invalid")
            watched_at = _canonical_utc(row.get("watched_at"))
            if watched_at != row.get("watched_at"):
                raise MigrationError("archive_invalid")
            history[key] = watched_at
            if len(history) > MAX_IDENTITIES:
                raise MigrationError("archive_invalid")
    return membership, history


def _read_evidence(
    path: Path,
) -> tuple[list[int], list[tuple[tuple[int, int, int], str | None]], int, dict[str, int]]:
    raw = _read_private_file(path, prefix="evidence", maximum_bytes=MAX_EVIDENCE_BYTES)
    value = _parse_json(raw, code="evidence_invalid")
    if not isinstance(value, dict) or set(value) != EVIDENCE_KEYS:
        raise MigrationError("evidence_invalid")
    membership = value.get("membership")
    history = value.get("history")
    next_up = value.get("nextUp")
    counts = value.get("counts")
    if (
        value.get("contractVersion") != "scrob-migration-evidence-v1"
        or not _is_int(value.get("listId"))
        or value["listId"] <= 0
        or not isinstance(membership, list)
        or not isinstance(history, list)
        or not isinstance(next_up, list)
        or not isinstance(counts, dict)
        or set(counts) != COUNT_KEYS
        or not all(_is_int(counts.get(key)) and counts[key] >= 0 for key in COUNT_KEYS)
        or len(membership) > MAX_IDENTITIES
        or len(history) > MAX_IDENTITIES
        or len(next_up) > MAX_IDENTITIES
    ):
        raise MigrationError("evidence_invalid")
    actual_membership: list[int] = []
    for item in membership:
        if not _is_int(item) or item <= 0:
            raise MigrationError("evidence_invalid")
        actual_membership.append(item)
    actual_history: list[tuple[tuple[int, int, int], str | None]] = []
    for row in history:
        if not isinstance(row, dict) or set(row) != HISTORY_KEYS:
            raise MigrationError("evidence_invalid")
        key = (row.get("tmdbId"), row.get("seasonNumber"), row.get("episodeNumber"))
        if not all(_is_int(item) and item > 0 for item in key):
            raise MigrationError("evidence_invalid")
        watched_at = _canonical_utc(row.get("watchedAt"))
        if watched_at != row.get("watchedAt"):
            raise MigrationError("evidence_invalid")
        actual_history.append((key, watched_at))
    seen_next_up: set[tuple[int, int, int, int]] = set()
    seen_next_up_shows: set[int] = set()
    seen_next_up_episodes: set[int] = set()
    for row in next_up:
        if not isinstance(row, dict) or set(row) != NEXT_UP_KEYS:
            raise MigrationError("evidence_invalid")
        key = (row.get("tmdbId"), row.get("tmdbEpisodeId"), row.get("seasonNumber"), row.get("episodeNumber"))
        if (
            not all(_is_int(item) and item > 0 for item in key)
            or key in seen_next_up
            or key[0] in seen_next_up_shows
            or key[1] in seen_next_up_episodes
        ):
            raise MigrationError("evidence_invalid")
        seen_next_up.add(key)
        seen_next_up_shows.add(key[0])
        seen_next_up_episodes.add(key[1])
    return actual_membership, actual_history, len(next_up), {key: counts[key] for key in sorted(COUNT_KEYS)}


def _read_key(path: Path) -> bytearray:
    raw = _read_private_file(path, prefix="environment", maximum_bytes=MAX_ENV_BYTES)
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError:
        raise MigrationError("environment_file_invalid") from None
    values: dict[str, str] = {}
    for line in text.splitlines():
        if not line or line.startswith("#"):
            continue
        if "=" not in line:
            raise MigrationError("environment_file_invalid")
        name, value = line.split("=", 1)
        if name != "SCROB_MIGRATION_HMAC_KEY":
            raise MigrationError("environment_key_rejected")
        if name in values:
            raise MigrationError("environment_file_invalid")
        values[name] = value
    if set(values) != {"SCROB_MIGRATION_HMAC_KEY"}:
        raise MigrationError("environment_file_invalid")
    encoded = values["SCROB_MIGRATION_HMAC_KEY"].encode("utf-8")
    if len(encoded) < 32 or len(encoded) > 4096 or b"\x00" in encoded:
        raise MigrationError("environment_file_invalid")
    return bytearray(encoded)


def _digest(key: bytearray, label: str, rows: object) -> str:
    payload = label.encode("ascii") + b"\x00" + json.dumps(
        rows,
        ensure_ascii=True,
        separators=(",", ":"),
        sort_keys=True,
    ).encode("utf-8")
    return hmac.new(bytes(key), payload, hashlib.sha256).hexdigest()


def _assert_safe_output(path: Path) -> None:
    try:
        parent = path.parent.lstat()
    except OSError:
        raise MigrationError("output_directory_unsafe") from None
    if (
        not stat.S_ISDIR(parent.st_mode)
        or stat.S_ISLNK(parent.st_mode)
        or (os.name != "nt" and not _is_private_directory_mode(parent.st_mode))
        or (hasattr(os, "geteuid") and parent.st_uid not in {0, os.geteuid()})
    ):
        raise MigrationError("output_directory_unsafe")
    try:
        metadata = path.lstat()
    except FileNotFoundError:
        return
    except OSError:
        raise MigrationError("output_target_unsafe") from None
    if (
        not stat.S_ISREG(metadata.st_mode)
        or stat.S_ISLNK(metadata.st_mode)
        or metadata.st_nlink != 1
        or not _is_private_mode(metadata.st_mode)
        or (hasattr(os, "geteuid") and metadata.st_uid not in {0, os.geteuid()})
    ):
        raise MigrationError("output_target_unsafe")


def _same_target(left: Path, right: Path) -> bool:
    try:
        return os.path.samefile(left, right)
    except OSError:
        return os.path.normcase(os.path.abspath(left)) == os.path.normcase(os.path.abspath(right))


def _fsync_parent_directory(path: Path) -> None:
    if os.name == "nt":
        return
    descriptor = os.open(path.parent, os.O_RDONLY | getattr(os, "O_DIRECTORY", 0))
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def _atomic_write(path: Path, value: object) -> None:
    _assert_safe_output(path)
    payload = (json.dumps(value, ensure_ascii=True, separators=(",", ":")) + "\n").encode("utf-8")
    descriptor = -1
    temporary: Path | None = None
    try:
        descriptor, temporary_name = tempfile.mkstemp(prefix=f".{path.name}.", dir=path.parent)
        temporary = Path(temporary_name)
        os.chmod(temporary, PRIVATE_MODE)
        with os.fdopen(descriptor, "wb", closefd=True) as handle:
            descriptor = -1
            handle.write(payload)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary, path)
        temporary = None
        os.chmod(path, PRIVATE_MODE)
        _fsync_parent_directory(path)
    except OSError:
        raise MigrationError("output_publish_failed") from None
    finally:
        if descriptor >= 0:
            os.close(descriptor)
        if temporary is not None:
            try:
                temporary.unlink()
            except OSError:
                pass


def reconcile_migration(
    archive_path: Path | str,
    evidence_path: Path | str,
    environment_path: Path | str,
    report_path: Path | str,
) -> dict[str, object]:
    archive_file = Path(archive_path)
    evidence_file = Path(evidence_path)
    environment_file = Path(environment_path)
    report_file = Path(report_path)
    if any(_same_target(report_file, item) for item in (archive_file, evidence_file, environment_file)):
        raise MigrationError("output_target_unsafe")
    _assert_safe_output(report_file)
    expected_membership, expected_history = _read_archive(archive_file)
    membership_rows, history_rows, next_up_count, observed_counts = _read_evidence(evidence_file)
    key = _read_key(environment_file)
    try:
        actual_membership = set(membership_rows)
        membership_duplicates = len(membership_rows) - len(actual_membership)
        actual_history_groups: dict[tuple[int, int, int], list[str | None]] = {}
        history_duplicates = 0
        for identity, watched_at in history_rows:
            group = actual_history_groups.setdefault(identity, [])
            if group:
                history_duplicates += 1
            group.append(watched_at)

        membership_missing = expected_membership - actual_membership
        membership_additional = actual_membership - expected_membership
        expected_keys = set(expected_history)
        actual_keys = set(actual_history_groups)
        history_missing = expected_keys - actual_keys
        history_additional = actual_keys - expected_keys
        history_conflicts = {
            identity
            for identity in expected_keys & actual_keys
            if expected_history[identity] not in actual_history_groups[identity]
            or len(set(actual_history_groups[identity])) > 1
        }
        duplicate_count = membership_duplicates + history_duplicates
        missing_count = len(membership_missing) + len(history_missing)
        additional_count = len(membership_additional) + len(history_additional)
        conflict_count = len(history_conflicts)

        reasons: list[str] = []
        if membership_missing:
            reasons.append("membership_missing")
        if membership_additional:
            reasons.append("membership_additional")
        if membership_duplicates:
            reasons.append("membership_duplicate")
        if history_missing:
            reasons.append("history_missing")
        if history_additional:
            reasons.append("history_additional")
        if history_duplicates:
            reasons.append("history_duplicate")
        if history_conflicts:
            reasons.append("history_conflict")
        if observed_counts != {
            "history": len(history_rows),
            "membership": len(membership_rows),
            "nextUp": next_up_count,
        }:
            reasons.append("evidence_count_mismatch")

        expected_membership_rows = sorted(expected_membership)
        actual_membership_rows = sorted(actual_membership)
        expected_history_rows = [
            [*identity, watched_at] for identity, watched_at in sorted(expected_history.items())
        ]
        actual_history_rows = sorted(
            [[*identity, watched_at] for identity, watched_at in history_rows],
            key=lambda row: (row[0], row[1], row[2], row[3] is not None, row[3] or ""),
        )
        membership_expected_digest = _digest(key, "membership", expected_membership_rows)
        membership_actual_digest = _digest(key, "membership", actual_membership_rows)
        history_expected_digest = _digest(key, "history", expected_history_rows)
        history_actual_digest = _digest(key, "history", actual_history_rows)
        if not hmac.compare_digest(membership_expected_digest, membership_actual_digest):
            reasons.append("membership_digest_mismatch")
        if not hmac.compare_digest(history_expected_digest, history_actual_digest):
            reasons.append("history_digest_mismatch")

        report: dict[str, object] = {
            "contractVersion": "scrob-migration-reconcile-v1",
            "status": "matched" if not reasons else "mismatch",
            "counts": {
                "membershipExpected": len(expected_membership),
                "membershipActual": len(membership_rows),
                "historyExpected": len(expected_history),
                "historyActual": len(history_rows),
                "missing": missing_count,
                "additional": additional_count,
                "duplicate": duplicate_count,
                "conflict": conflict_count,
            },
            "digests": {
                "membershipExpected": membership_expected_digest,
                "membershipActual": membership_actual_digest,
                "historyExpected": history_expected_digest,
                "historyActual": history_actual_digest,
            },
            "reasons": sorted(set(reasons)),
        }
        _atomic_write(report_file, report)
        if reasons:
            raise ReconciliationMismatch(report)
        return report
    finally:
        for index in range(len(key)):
            key[index] = 0
        key.clear()


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Reconcile protected Scrob migration evidence.")
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--evidence", required=True, type=Path)
    parser.add_argument("--hmac-env-file", required=True, type=Path)
    parser.add_argument("--report", required=True, type=Path)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        report = reconcile_migration(args.archive, args.evidence, args.hmac_env_file, args.report)
    except ReconciliationMismatch as error:
        counts = error.report["counts"]
        print(
            f"status=mismatch missing={counts['missing']} additional={counts['additional']} "
            f"duplicate={counts['duplicate']} conflict={counts['conflict']}",
            file=sys.stderr,
        )
        return 2
    except MigrationError as error:
        print(f"error={error}", file=sys.stderr)
        return 1
    counts = report["counts"]
    print(
        f"status=matched membership={counts['membershipActual']} history={counts['historyActual']}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
