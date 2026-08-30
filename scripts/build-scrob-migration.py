#!/usr/bin/env python3
"""Build the one-time, identity-only Scrob TV migration archive."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import stat
import sys
import tempfile
import zipfile
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


PRIVATE_MODE = 0o600
MAX_INPUT_BYTES = 64 * 1024 * 1024
MAX_JSON_DEPTH = 64
MAX_JSON_ITEMS = 1_000_000
MAX_SHOWS = 100_000
MAX_EPISODES = 500_000
HISTORY_CHUNK_SIZE = 1_000

TOP_LEVEL_KEYS = {
    "schemaVersion",
    "generationId",
    "publishedAt",
    "generatedAt",
    "kind",
    "mutationCapable",
    "destinationSync",
    "healthReasons",
    "plexHistory",
    "shows",
    "cleanupAuthorizations",
}
SHOW_KEYS = {
    "traktId",
    "tvdbId",
    "tmdbId",
    "imdbId",
    "title",
    "year",
    "identityStatus",
    "inTraktWatchlist",
    "lifecycleState",
    "lifecycleVersion",
    "traktStatus",
    "aired",
    "completed",
    "lastWatchedEpisode",
    "nextEpisode",
    "sonarrDesired",
    "sonarrMonitoredDesired",
    "plexWatchlistDesired",
    "seasons",
    "polandAvailability",
    "blockers",
}
SEASON_KEYS = {
    "seasonNumber",
    "aired",
    "completed",
    "monitoredDesired",
    "searchAiredUnwatchedEpisodes",
    "cleanupState",
    "polandAvailability",
    "episodes",
}
EPISODE_KEYS = {
    "traktEpisodeId",
    "seasonNumber",
    "episodeNumber",
    "tvdbId",
    "title",
    "firstAired",
    "aired",
    "watched",
    "lastWatchedAt",
    "plexRatingKey",
    "watchedByConfiguredPlexAccount",
    "plexLastViewedAt",
}
AVAILABILITY_KEYS = {"state", "region", "fetchedAt", "link", "offers"}
OFFER_KEYS = {"providerId", "providerName", "category", "logoUrl"}
PLEX_HISTORY_KEYS = {
    "capable",
    "bootstrapComplete",
    "machineIdentifier",
    "accountId",
    "librarySectionId",
    "librarySectionTitle",
    "collectedAt",
    "watermark",
}


class MigrationError(Exception):
    """A stable, deliberately redacted migration failure."""


def _is_int(value: object) -> bool:
    return type(value) is int


def _is_private_mode(mode: int) -> bool:
    observed = stat.S_IMODE(mode)
    # CPython maps Windows' owner write bit to every synthetic POSIX class.
    # POSIX deployments retain the exact 0600 requirement.
    return observed == (0o666 if os.name == "nt" else PRIVATE_MODE)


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
    flags = os.O_RDONLY | getattr(os, "O_BINARY", 0)
    if hasattr(os, "O_NOFOLLOW"):
        flags |= os.O_NOFOLLOW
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


def _walk_json(value: object, depth: int = 0) -> int:
    if depth > MAX_JSON_DEPTH:
        raise MigrationError("input_json_too_complex")
    if isinstance(value, dict):
        total = len(value)
        for child in value.values():
            total += _walk_json(child, depth + 1)
    elif isinstance(value, list):
        total = len(value)
        for child in value:
            total += _walk_json(child, depth + 1)
    else:
        total = 1
    if total > MAX_JSON_ITEMS:
        raise MigrationError("input_json_too_complex")
    return total


def _reject_duplicate_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise MigrationError("input_json_malformed")
        result[key] = value
    return result


def _reject_nonfinite(_: str) -> object:
    raise MigrationError("input_json_malformed")


def _parse_input(path: Path) -> dict[str, object]:
    raw = _read_private_file(path, prefix="input", maximum_bytes=MAX_INPUT_BYTES)
    try:
        value = json.loads(
            raw.decode("utf-8"),
            object_pairs_hook=_reject_duplicate_object,
            parse_constant=_reject_nonfinite,
        )
    except MigrationError:
        raise
    except (UnicodeDecodeError, json.JSONDecodeError):
        raise MigrationError("input_json_malformed") from None
    _walk_json(value)
    if not isinstance(value, dict):
        raise MigrationError("input_shape_rejected")
    if value.get("schemaVersion") != "2":
        raise MigrationError("input_schema_rejected")
    if set(value) != TOP_LEVEL_KEYS:
        raise MigrationError("input_shape_rejected")
    shows = value.get("shows")
    if not isinstance(shows, list) or len(shows) > MAX_SHOWS:
        raise MigrationError("input_shape_rejected")
    if not _valid_envelope(value):
        raise MigrationError("input_shape_rejected")
    return value


def _valid_envelope(value: dict[str, object]) -> bool:
    destination = value.get("destinationSync")
    health = value.get("healthReasons")
    plex = value.get("plexHistory")
    cleanup = value.get("cleanupAuthorizations")
    return (
        isinstance(value.get("generationId"), str)
        and bool(value.get("generationId"))
        and isinstance(value.get("publishedAt"), str)
        and isinstance(value.get("generatedAt"), str)
        and isinstance(value.get("kind"), str)
        and type(value.get("mutationCapable")) is bool
        and isinstance(destination, dict)
        and set(destination) == {"capable", "blockers"}
        and type(destination.get("capable")) is bool
        and _string_list(destination.get("blockers"))
        and _string_list(health)
        and isinstance(plex, dict)
        and set(plex) == PLEX_HISTORY_KEYS
        and type(plex.get("capable")) is bool
        and type(plex.get("bootstrapComplete")) is bool
        and isinstance(cleanup, list)
        and len(cleanup) == 0
    )


def _string_list(value: object) -> bool:
    return isinstance(value, list) and all(isinstance(item, str) for item in value)


def _valid_nullable(value: object, expected: type) -> bool:
    return value is None or type(value) is expected


def _valid_availability(value: object) -> bool:
    if not isinstance(value, dict) or set(value) != AVAILABILITY_KEYS:
        return False
    offers = value.get("offers")
    return (
        isinstance(value.get("state"), str)
        and isinstance(value.get("region"), str)
        and _valid_nullable(value.get("fetchedAt"), str)
        and _valid_nullable(value.get("link"), str)
        and isinstance(offers, list)
        and all(
            isinstance(item, dict)
            and set(item) == OFFER_KEYS
            and _is_int(item.get("providerId"))
            and isinstance(item.get("providerName"), str)
            and isinstance(item.get("category"), str)
            and _valid_nullable(item.get("logoUrl"), str)
            for item in offers
        )
    )


def _valid_episode_shape(value: object) -> bool:
    if not isinstance(value, dict) or set(value) != EPISODE_KEYS:
        return False
    return (
        _is_int(value.get("traktEpisodeId"))
        and _is_int(value.get("seasonNumber"))
        and _is_int(value.get("episodeNumber"))
        and _valid_nullable(value.get("tvdbId"), int)
        and _valid_nullable(value.get("title"), str)
        and _valid_nullable(value.get("firstAired"), str)
        and type(value.get("aired")) is bool
        and type(value.get("watched")) is bool
        and _valid_nullable(value.get("lastWatchedAt"), str)
        and _valid_nullable(value.get("plexRatingKey"), str)
        and (value.get("watchedByConfiguredPlexAccount") is None or type(value.get("watchedByConfiguredPlexAccount")) is bool)
        and _valid_nullable(value.get("plexLastViewedAt"), str)
    )


def _valid_season_shape(value: object) -> bool:
    if not isinstance(value, dict) or set(value) != SEASON_KEYS:
        return False
    return (
        _is_int(value.get("seasonNumber"))
        and _is_int(value.get("aired"))
        and _is_int(value.get("completed"))
        and type(value.get("monitoredDesired")) is bool
        and isinstance(value.get("searchAiredUnwatchedEpisodes"), list)
        and all(_is_int(item) for item in value["searchAiredUnwatchedEpisodes"])
        and isinstance(value.get("cleanupState"), str)
        and _valid_availability(value.get("polandAvailability"))
        and isinstance(value.get("episodes"), list)
    )


def _valid_show_shape(value: object) -> bool:
    if not isinstance(value, dict) or set(value) != SHOW_KEYS:
        return False
    seasons = value.get("seasons")
    return (
        _is_int(value.get("traktId"))
        and _valid_nullable(value.get("tvdbId"), int)
        and _valid_nullable(value.get("tmdbId"), int)
        and _valid_nullable(value.get("imdbId"), str)
        and isinstance(value.get("title"), str)
        and _valid_nullable(value.get("year"), int)
        and isinstance(value.get("identityStatus"), str)
        and type(value.get("inTraktWatchlist")) is bool
        and value.get("lifecycleState") in {"active", "caught_up", "source_removed"}
        and _is_int(value.get("lifecycleVersion"))
        and isinstance(value.get("traktStatus"), str)
        and _is_int(value.get("aired"))
        and _is_int(value.get("completed"))
        and (value.get("lastWatchedEpisode") is None or _valid_episode_shape(value.get("lastWatchedEpisode")))
        and (value.get("nextEpisode") is None or _valid_episode_shape(value.get("nextEpisode")))
        and type(value.get("sonarrDesired")) is bool
        and type(value.get("sonarrMonitoredDesired")) is bool
        and type(value.get("plexWatchlistDesired")) is bool
        and isinstance(seasons, list)
        and _valid_availability(value.get("polandAvailability"))
        and _string_list(value.get("blockers"))
    )


def _canonical_utc(value: object) -> str | None:
    if value is None:
        return None
    if not isinstance(value, str) or not value or len(value) > 64:
        raise ValueError
    source = value[:-1] + "+00:00" if value.endswith("Z") else value
    try:
        parsed = datetime.fromisoformat(source)
    except ValueError:
        raise ValueError from None
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise ValueError
    parsed = parsed.astimezone(timezone.utc)
    if parsed.microsecond:
        return parsed.isoformat(timespec="microseconds").replace("+00:00", "Z")
    return parsed.isoformat(timespec="seconds").replace("+00:00", "Z")


def _utc_instant(value: str) -> datetime:
    return datetime.fromisoformat(value[:-1] + "+00:00")


def _extract(value: dict[str, object]) -> tuple[list[int], list[dict[str, object]], dict[str, object]]:
    reasons: Counter[str] = Counter()
    membership: set[int] = set()
    history: dict[tuple[int, int, int], str | None] = {}
    shows_input = len(value["shows"])
    episodes_input = 0

    for candidate in value["shows"]:
        if not _valid_show_shape(candidate):
            reasons["show_malformed"] += 1
            continue
        show_value: dict[str, Any] = candidate
        tmdb_id = show_value["tmdbId"]
        if not _is_int(tmdb_id) or tmdb_id <= 0:
            reasons["show_tmdb_missing"] += 1
            continue
        if show_value["identityStatus"] not in {"verified", "missing"}:
            reasons["show_identity_uncertain"] += 1
            continue
        if show_value["inTraktWatchlist"]:
            if show_value["lifecycleState"] != "active":
                reasons["watchlist_lifecycle_inconsistent"] += 1
            else:
                if tmdb_id in membership:
                    reasons["watchlist_duplicate"] += 1
                membership.add(tmdb_id)

        for season in show_value["seasons"]:
            if not _valid_season_shape(season):
                reasons["season_malformed"] += 1
                continue
            if episodes_input + len(season["episodes"]) > MAX_EPISODES:
                raise MigrationError("input_shape_rejected")
            season_number = season["seasonNumber"]
            for candidate_episode in season["episodes"]:
                episodes_input += 1
                if not _valid_episode_shape(candidate_episode):
                    reasons["episode_malformed"] += 1
                    continue
                episode_value: dict[str, Any] = candidate_episode
                episode_season = episode_value["seasonNumber"]
                episode_number = episode_value["episodeNumber"]
                if episode_season == 0:
                    reasons["episode_special"] += 1
                    continue
                if episode_season <= 0 or episode_number <= 0 or episode_season != season_number:
                    reasons["episode_malformed_position"] += 1
                    continue
                if not episode_value["watched"]:
                    reasons["episode_not_completed"] += 1
                    continue
                try:
                    watched_at = _canonical_utc(episode_value["lastWatchedAt"])
                except ValueError:
                    reasons["episode_timestamp_invalid"] += 1
                    continue
                key = (tmdb_id, episode_season, episode_number)
                if key in history:
                    reasons["history_duplicate"] += 1
                    previous = history[key]
                    if watched_at is not None and (
                        previous is None or _utc_instant(watched_at) > _utc_instant(previous)
                    ):
                        history[key] = watched_at
                else:
                    history[key] = watched_at

    history_rows = [
        {
            "watched_at": watched_at,
            "type": "episode",
            "episode": {"season": season_number, "number": episode_number},
            "show": {"ids": {"tmdb": tmdb_id}},
        }
        for (tmdb_id, season_number, episode_number), watched_at in sorted(history.items())
    ]
    counts = {
        "showsInput": shows_input,
        "episodesInput": episodes_input,
        "membershipAccepted": len(membership),
        "historyAccepted": len(history_rows),
        "skipped": sum(reasons.values()),
    }
    report = {
        "contractVersion": "scrob-migration-build-v1",
        "status": "built",
        "counts": counts,
        "reasonCounts": dict(sorted(reasons.items())),
    }
    return sorted(membership), history_rows, report


def _json_bytes(value: object) -> bytes:
    return (json.dumps(value, ensure_ascii=True, separators=(",", ":"), sort_keys=False) + "\n").encode("utf-8")


def _build_zip(membership: list[int], history: list[dict[str, object]]) -> bytes:
    entries: list[tuple[str, bytes]] = [
        ("user-profile.json", _json_bytes({})),
        (
            "lists-watchlist.json",
            _json_bytes([{"type": "show", "show": {"ids": {"tmdb": item}}} for item in membership]),
        ),
    ]
    chunks = [history[index:index + HISTORY_CHUNK_SIZE] for index in range(0, len(history), HISTORY_CHUNK_SIZE)] or [[]]
    entries.extend(
        (f"watched-history-{index}.json", _json_bytes(chunk))
        for index, chunk in enumerate(chunks, start=1)
    )

    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name, payload in entries:
            info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = PRIVATE_MODE << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(info, payload, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    return buffer.getvalue()


def _assert_safe_parent(path: Path) -> None:
    parent = path.parent
    try:
        metadata = parent.lstat()
    except OSError:
        raise MigrationError("output_directory_unsafe") from None
    if (
        not stat.S_ISDIR(metadata.st_mode)
        or stat.S_ISLNK(metadata.st_mode)
        or (os.name != "nt" and not _is_private_directory_mode(metadata.st_mode))
        or (hasattr(os, "geteuid") and metadata.st_uid not in {0, os.geteuid()})
    ):
        raise MigrationError("output_directory_unsafe")


def _assert_safe_output(path: Path) -> None:
    _assert_safe_parent(path)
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


def _atomic_write(path: Path, payload: bytes) -> None:
    _assert_safe_output(path)
    descriptor = -1
    temporary: Path | None = None
    try:
        descriptor, raw_path = tempfile.mkstemp(prefix=f".{path.name}.", dir=path.parent)
        temporary = Path(raw_path)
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
    except MigrationError:
        raise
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


def build_migration(input_path: Path | str, archive_path: Path | str, report_path: Path | str) -> dict[str, object]:
    source = Path(input_path)
    archive = Path(archive_path)
    report = Path(report_path)
    if _same_target(archive, report) or _same_target(source, archive) or _same_target(source, report):
        raise MigrationError("output_target_unsafe")
    value = _parse_input(source)
    membership, history, result = _extract(value)
    archive_payload = _build_zip(membership, history)
    result = {**result, "archiveSha256": hashlib.sha256(archive_payload).hexdigest()}
    pending_payload = _json_bytes(
        {"contractVersion": "scrob-migration-build-v1", "status": "pending"}
    )
    report_payload = _json_bytes(result)
    _assert_safe_output(archive)
    _assert_safe_output(report)
    _atomic_write(report, pending_payload)
    _atomic_write(archive, archive_payload)
    _atomic_write(report, report_payload)
    return result


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Build a protected Scrob TV migration archive.")
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--report", required=True, type=Path)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        report = build_migration(args.input, args.archive, args.report)
    except MigrationError as error:
        print(f"error={error}", file=sys.stderr)
        return 1
    counts = report["counts"]
    print(
        f"status=built membership={counts['membershipAccepted']} history={counts['historyAccepted']} skipped={counts['skipped']}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
