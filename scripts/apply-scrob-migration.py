#!/usr/bin/env python3
"""Apply a protected Scrob TV migration archive through Scrob 1.52.1 APIs."""

from __future__ import annotations

import argparse
import hashlib
import hmac
import http.client
import ipaddress
import json
import os
import socket
import ssl
import stat
import sys
import tempfile
import time
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from typing import Callable
from urllib.parse import urlencode, urlsplit


PRIVATE_MODE = 0o600
MAX_ENV_BYTES = 64 * 1024
MAX_BUILD_REPORT_BYTES = 1024 * 1024
MAX_ARCHIVE_BYTES = 128 * 1024 * 1024
MAX_ZIP_ENTRY_BYTES = 100 * 1024 * 1024
MAX_ZIP_TOTAL_BYTES = 500 * 1024 * 1024
MAX_RESPONSE_BYTES = 16 * 1024 * 1024
MAX_JSON_DEPTH = 64
MAX_JSON_ITEMS = 1_000_000
MAX_HISTORY_PAGES = 5_000
MAX_MEMBERSHIP_ITEMS = 100_000
MAX_HISTORY_ITEMS = 500_000
MAX_HISTORY_ARCHIVE_MEMBERS = 500
MAX_NEXT_UP_ITEMS = 10_000
HISTORY_PAGE_SIZE = 100
MAX_IMPORT_POLLS = 120
IMPORT_POLL_SECONDS = 2.0
TARGET_LIST_NAME = "TV Watchlist"
ENV_KEYS = {
    "SCROB_BASE_URL",
    "SCROB_USERNAME",
    "SCROB_PASSWORD",
    "SCROB_API_KEY",
    "SCROB_ALLOW_PRIVATE_HTTP",
}


class MigrationError(Exception):
    """A stable, deliberately redacted migration failure."""


class HttpResponse:
    def __init__(self, status: int, content_type: str | None, body: bytes):
        self.status = status
        self.content_type = content_type
        self.body = body


class TimeoutPolicy:
    def __init__(self, connect: float = 10.0, read: float = 30.0, total: float = 60.0):
        if connect <= 0 or read <= 0 or total <= 0:
            raise MigrationError("http_timeout_invalid")
        self.connect = connect
        self.read = read
        self.total = total


class TokenSecret:
    """Best-effort mutable bearer-token storage with explicit overwrite."""

    def __init__(self, value: str):
        if not value:
            raise MigrationError("login_response_invalid")
        self._buffer = bytearray(value.encode("utf-8"))
        self.is_cleared = False

    def header_value(self) -> str:
        if self.is_cleared:
            raise MigrationError("authentication_state_invalid")
        return "Bearer " + self._buffer.decode("utf-8")

    def clear(self) -> None:
        for index in range(len(self._buffer)):
            self._buffer[index] = 0
        self._buffer.clear()
        self.is_cleared = True


def _is_int(value: object) -> bool:
    return type(value) is int


def _reject_nonfinite(_: str) -> object:
    raise ValueError("nonfinite")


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


def _read_env(path: Path) -> dict[str, str]:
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
        key, value = line.split("=", 1)
        if key not in ENV_KEYS:
            raise MigrationError("environment_key_rejected")
        if key in values or not value or len(value) > 16_384 or "\x00" in value:
            raise MigrationError("environment_file_invalid")
        values[key] = value
    if set(values) != ENV_KEYS:
        raise MigrationError("environment_file_invalid")
    if values["SCROB_ALLOW_PRIVATE_HTTP"] not in {"true", "false"}:
        raise MigrationError("environment_file_invalid")
    return values


def _validate_base_url(value: str, allow_private_http: bool) -> str:
    try:
        parsed = urlsplit(value)
        port = parsed.port
    except ValueError:
        raise MigrationError("http_endpoint_rejected") from None
    if (
        parsed.scheme not in {"https", "http"}
        or not parsed.hostname
        or parsed.username is not None
        or parsed.password is not None
        or parsed.query
        or parsed.fragment
        or parsed.path not in {"", "/"}
        or port is not None and not (1 <= port <= 65535)
    ):
        raise MigrationError("http_endpoint_rejected")
    if parsed.scheme == "http":
        if not allow_private_http:
            raise MigrationError("http_endpoint_rejected")
        host = parsed.hostname
        try:
            address = ipaddress.ip_address(host)
        except ValueError:
            raise MigrationError("http_endpoint_rejected") from None
        allowed = address.is_loopback
        if isinstance(address, ipaddress.IPv4Address):
            allowed = allowed or any(
                address in network
                for network in (
                    ipaddress.IPv4Network("10.0.0.0/8"),
                    ipaddress.IPv4Network("172.16.0.0/12"),
                    ipaddress.IPv4Network("192.168.0.0/16"),
                )
            )
        else:
            allowed = allowed or address in ipaddress.IPv6Network("fc00::/7")
        if not allowed:
            raise MigrationError("http_endpoint_rejected")
    return value.rstrip("/")


class SafeHttpTransport:
    """Direct HTTP transport: no proxy, redirect, cookie, or ambient credential use."""

    def __init__(self, base_url: str, timeouts: TimeoutPolicy | None = None):
        self._parsed = urlsplit(base_url)
        self._timeouts = timeouts or TimeoutPolicy()

    def request(
        self,
        method: str,
        path: str,
        headers: dict[str, str],
        body: bytes | None = None,
        content_type: str | None = None,
    ) -> HttpResponse:
        if not path.startswith("/") or "\r" in path or "\n" in path:
            raise MigrationError("http_request_invalid")
        deadline = time.monotonic() + self._timeouts.total
        connection: http.client.HTTPConnection | None = None
        request_headers = {"Accept": "application/json", "Connection": "close", **headers}
        if content_type:
            request_headers["Content-Type"] = content_type
        try:
            connect_timeout = min(self._timeouts.connect, max(0.001, deadline - time.monotonic()))
            port = self._parsed.port
            if self._parsed.scheme == "https":
                connection = http.client.HTTPSConnection(
                    self._parsed.hostname,
                    port,
                    timeout=connect_timeout,
                    context=ssl.create_default_context(),
                )
            else:
                connection = http.client.HTTPConnection(
                    self._parsed.hostname,
                    port,
                    timeout=connect_timeout,
                )
            connection.request(method, path, body=body, headers=request_headers)
            response = connection.getresponse()
            if connection.sock is not None:
                connection.sock.settimeout(min(self._timeouts.read, max(0.001, deadline - time.monotonic())))
            declared = response.getheader("Content-Length")
            if declared is not None:
                try:
                    if int(declared) > MAX_RESPONSE_BYTES:
                        raise MigrationError("http_response_oversize")
                except ValueError:
                    raise MigrationError("http_response_malformed") from None
            if response.getheader("Content-Encoding") not in {None, "identity"}:
                raise MigrationError("http_response_malformed")
            chunks: list[bytes] = []
            total = 0
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise MigrationError("http_timeout")
                if connection.sock is not None:
                    connection.sock.settimeout(min(self._timeouts.read, remaining))
                chunk = response.read(min(64 * 1024, MAX_RESPONSE_BYTES + 1 - total))
                if not chunk:
                    break
                total += len(chunk)
                if total > MAX_RESPONSE_BYTES:
                    raise MigrationError("http_response_oversize")
                chunks.append(chunk)
            return HttpResponse(response.status, response.getheader("Content-Type"), b"".join(chunks))
        except MigrationError:
            raise
        except (TimeoutError, socket.timeout):
            raise MigrationError("http_timeout") from None
        except (OSError, http.client.HTTPException, ssl.SSLError):
            raise MigrationError("http_unavailable") from None
        finally:
            if connection is not None:
                connection.close()


def _walk_json(value: object, depth: int = 0) -> int:
    if depth > MAX_JSON_DEPTH:
        raise MigrationError("http_response_malformed")
    if isinstance(value, dict):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value.values())
    elif isinstance(value, list):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value)
    else:
        total = 1
    if total > MAX_JSON_ITEMS:
        raise MigrationError("http_response_malformed")
    return total


def _unique_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise MigrationError("http_response_malformed")
        result[key] = value
    return result


def _request_json(
    transport: object,
    method: str,
    path: str,
    headers: dict[str, str],
    *,
    body: bytes | None = None,
    content_type: str | None = None,
    expected_statuses: set[int] | None = None,
) -> tuple[int, object]:
    try:
        response = transport.request(method, path, headers, body=body, content_type=content_type)
    except MigrationError:
        raise
    except TimeoutError:
        raise MigrationError("http_timeout") from None
    except Exception:
        raise MigrationError("http_unavailable") from None
    if 300 <= response.status <= 399:
        raise MigrationError("http_redirect_rejected")
    if len(response.body) > MAX_RESPONSE_BYTES:
        raise MigrationError("http_response_oversize")
    media_type = (response.content_type or "").split(";", 1)[0].strip().lower()
    if media_type != "application/json":
        raise MigrationError("http_response_malformed")
    try:
        value = json.loads(
            response.body.decode("utf-8"),
            object_pairs_hook=_unique_object,
            parse_constant=_reject_nonfinite,
        )
    except MigrationError:
        raise
    except (UnicodeDecodeError, json.JSONDecodeError, ValueError):
        raise MigrationError("http_response_malformed") from None
    _walk_json(value)
    accepted = expected_statuses or {200}
    if response.status not in accepted:
        raise MigrationError("http_request_rejected")
    return response.status, value


def _canonical_utc(value: object) -> str | None:
    if value is None:
        return None
    if not isinstance(value, str) or not value or len(value) > 64:
        raise MigrationError("http_response_malformed")
    source = value[:-1] + "+00:00" if value.endswith("Z") else value
    try:
        parsed = datetime.fromisoformat(source)
    except ValueError:
        raise MigrationError("http_response_malformed") from None
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise MigrationError("http_response_malformed")
    parsed = parsed.astimezone(timezone.utc)
    if parsed.microsecond:
        return parsed.isoformat(timespec="microseconds").replace("+00:00", "Z")
    return parsed.isoformat(timespec="seconds").replace("+00:00", "Z")


def _read_expected_archive(path: Path) -> tuple[set[int], dict[tuple[int, int, int], str | None], bytes]:
    content = _read_private_file(path, prefix="archive", maximum_bytes=MAX_ARCHIVE_BYTES)
    try:
        archive = zipfile.ZipFile(__import__("io").BytesIO(content))
    except zipfile.BadZipFile:
        raise MigrationError("archive_invalid") from None
    infos = archive.infolist()
    names = [info.filename for info in infos]
    if len(names) != len(set(names)) or "user-profile.json" not in names or "lists-watchlist.json" not in names:
        raise MigrationError("archive_invalid")
    history_names: list[str] = []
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
    expected_history_names = [f"watched-history-{index}.json" for index in range(1, len(history_names) + 1)]
    if history_names != expected_history_names or set(names) != {"user-profile.json", "lists-watchlist.json", *history_names}:
        raise MigrationError("archive_invalid")
    total = 0

    def load(name: str) -> object:
        nonlocal total
        info = archive.getinfo(name)
        if info.is_dir() or info.file_size > MAX_ZIP_ENTRY_BYTES:
            raise MigrationError("archive_invalid")
        try:
            value_bytes = archive.read(name)
        except (OSError, zipfile.BadZipFile, RuntimeError):
            raise MigrationError("archive_invalid") from None
        total += len(value_bytes)
        if len(value_bytes) > MAX_ZIP_ENTRY_BYTES or total > MAX_ZIP_TOTAL_BYTES:
            raise MigrationError("archive_invalid")
        try:
            value = json.loads(
                value_bytes.decode("utf-8"),
                object_pairs_hook=_unique_object,
                parse_constant=_reject_nonfinite,
            )
            _walk_json(value)
            return value
        except Exception:
            raise MigrationError("archive_invalid") from None

    if load("user-profile.json") != {}:
        raise MigrationError("archive_invalid")
    membership_rows = load("lists-watchlist.json")
    if not isinstance(membership_rows, list) or len(membership_rows) > MAX_MEMBERSHIP_ITEMS:
        raise MigrationError("archive_invalid")
    membership: set[int] = set()
    for row in membership_rows:
        try:
            tmdb_id = row["show"]["ids"]["tmdb"]
        except (KeyError, TypeError):
            raise MigrationError("archive_invalid") from None
        if (
            not isinstance(row, dict)
            or set(row) != {"type", "show"}
            or row.get("type") != "show"
            or not isinstance(row.get("show"), dict)
            or set(row["show"]) != {"ids"}
            or not isinstance(row["show"]["ids"], dict)
            or set(row["show"]["ids"]) != {"tmdb"}
            or not _is_int(tmdb_id)
            or tmdb_id <= 0
            or tmdb_id in membership
        ):
            raise MigrationError("archive_invalid")
        membership.add(tmdb_id)
    expected_history: dict[tuple[int, int, int], str | None] = {}
    for name in history_names:
        rows = load(name)
        if not isinstance(rows, list):
            raise MigrationError("archive_invalid")
        for row in rows:
            try:
                tmdb_id = row["show"]["ids"]["tmdb"]
                season = row["episode"]["season"]
                number = row["episode"]["number"]
                watched_at = row["watched_at"]
            except (KeyError, TypeError):
                raise MigrationError("archive_invalid") from None
            key = (tmdb_id, season, number)
            if (
                not isinstance(row, dict)
                or set(row) != {"watched_at", "type", "episode", "show"}
                or row.get("type") != "episode"
                or not all(_is_int(item) and item > 0 for item in key)
                or key in expected_history
            ):
                raise MigrationError("archive_invalid")
            canonical = _canonical_utc(watched_at)
            if canonical != watched_at:
                raise MigrationError("archive_invalid")
            expected_history[key] = canonical
            if len(expected_history) > MAX_HISTORY_ITEMS:
                raise MigrationError("archive_invalid")
    return membership, expected_history, content


def _read_build_report(path: Path, archive: bytes) -> None:
    raw = _read_private_file(path, prefix="build_report", maximum_bytes=MAX_BUILD_REPORT_BYTES)
    try:
        value = json.loads(
            raw.decode("utf-8"),
            object_pairs_hook=_unique_object,
            parse_constant=_reject_nonfinite,
        )
        _walk_json(value)
    except Exception:
        raise MigrationError("build_report_invalid") from None
    if (
        not isinstance(value, dict)
        or set(value) != {"contractVersion", "status", "counts", "reasonCounts", "archiveSha256"}
        or value.get("contractVersion") != "scrob-migration-build-v1"
        or value.get("status") != "built"
        or not isinstance(value.get("counts"), dict)
        or not isinstance(value.get("reasonCounts"), dict)
        or set(value["counts"])
        != {"showsInput", "episodesInput", "membershipAccepted", "historyAccepted", "skipped"}
        or not all(_is_int(item) and item >= 0 for item in value["counts"].values())
        or not all(
            isinstance(key, str) and key and _is_int(item) and item >= 0
            for key, item in value["reasonCounts"].items()
        )
    ):
        raise MigrationError("build_report_invalid")
    digest = value.get("archiveSha256")
    if (
        not isinstance(digest, str)
        or len(digest) != 64
        or any(character not in "0123456789abcdef" for character in digest)
        or not hmac.compare_digest(digest, hashlib.sha256(archive).hexdigest())
    ):
        raise MigrationError("build_report_mismatch")


def _bearer_headers(token: TokenSecret) -> dict[str, str]:
    return {"Authorization": token.header_value()}


def _api_headers(api_key: str) -> dict[str, str]:
    return {"X-Api-Key": api_key}


def _login(transport: object, username: str, password: str) -> TokenSecret:
    _, value = _request_json(
        transport,
        "POST",
        "/auth/login",
        {},
        body=urlencode({"username": username, "password": password}).encode("utf-8"),
        content_type="application/x-www-form-urlencoded",
    )
    if not isinstance(value, dict):
        raise MigrationError("login_response_invalid")
    if value.get("requires_2fa") is not False or value.get("token_type") != "bearer":
        raise MigrationError("login_response_invalid")
    access_token = value.get("access_token")
    if not isinstance(access_token, str) or not access_token:
        raise MigrationError("login_response_invalid")
    return TokenSecret(access_token)


def _list_summaries(transport: object, token: TokenSecret) -> list[dict[str, object]]:
    _, value = _request_json(transport, "GET", "/lists", _bearer_headers(token))
    if not isinstance(value, dict) or not isinstance(value.get("lists"), list) or len(value["lists"]) > 10_000:
        raise MigrationError("target_list_invalid")
    summaries = value["lists"]
    if not all(isinstance(item, dict) for item in summaries):
        raise MigrationError("target_list_invalid")
    return summaries


def _find_or_create_target_list(transport: object, token: TokenSecret) -> int:
    summaries = _list_summaries(transport, token)
    matches = [item for item in summaries if item.get("name") == TARGET_LIST_NAME]
    if len(matches) > 1:
        raise MigrationError("target_list_ambiguous")
    if not matches:
        body = json.dumps(
            {"name": TARGET_LIST_NAME, "description": None, "privacy_level": "private"},
            separators=(",", ":"),
        ).encode("utf-8")
        _request_json(
            transport,
            "POST",
            "/lists",
            _bearer_headers(token),
            body=body,
            content_type="application/json",
            expected_statuses={201},
        )
        matches = [item for item in _list_summaries(transport, token) if item.get("name") == TARGET_LIST_NAME]
        if len(matches) != 1:
            raise MigrationError("target_list_ambiguous")
    summary = matches[0]
    list_id = summary.get("id")
    if not _is_int(list_id) or list_id <= 0 or summary.get("privacy_level") != "private":
        raise MigrationError("target_list_invalid")
    return list_id


def _read_target_membership(transport: object, api_key: str, list_id: int) -> set[int]:
    _, value = _request_json(transport, "GET", f"/lists/{list_id}", _api_headers(api_key))
    if not isinstance(value, dict):
        raise MigrationError("target_list_invalid")
    items = value.get("items")
    if (
        value.get("id") != list_id
        or value.get("name") != TARGET_LIST_NAME
        or value.get("privacy_level") != "private"
        or value.get("is_owner") is not True
        or not _is_int(value.get("item_count"))
        or not isinstance(items, list)
        or value.get("item_count") != len(items)
        or len(items) > MAX_MEMBERSHIP_ITEMS
    ):
        raise MigrationError("target_list_invalid")
    membership: set[int] = set()
    for item in items:
        if not isinstance(item, dict) or item.get("list_id") != list_id or not isinstance(item.get("media"), dict):
            raise MigrationError("target_list_invalid")
        media = item["media"]
        tmdb_id = media.get("tmdb_id")
        if media.get("type") != "series" or not _is_int(tmdb_id) or tmdb_id <= 0 or tmdb_id in membership:
            raise MigrationError("target_list_invalid")
        membership.add(tmdb_id)
    return membership


def _read_history(transport: object, api_key: str) -> dict[tuple[int, int, int], str | None]:
    history: dict[tuple[int, int, int], str | None] = {}
    page = 1
    expected_total: int | None = None
    expected_pages: int | None = None
    while True:
        _, value = _request_json(
            transport,
            "GET",
            f"/history?page={page}&page_size={HISTORY_PAGE_SIZE}&type=episode",
            _api_headers(api_key),
        )
        if not isinstance(value, dict):
            raise MigrationError("history_response_invalid")
        total = value.get("total_results")
        total_pages = value.get("total_pages")
        results = value.get("results")
        if (
            value.get("page") != page
            or value.get("page_size") != HISTORY_PAGE_SIZE
            or not _is_int(total)
            or total < 0
            or total > MAX_HISTORY_ITEMS
            or not _is_int(total_pages)
            or total_pages <= 0
            or total_pages > MAX_HISTORY_PAGES
            or not isinstance(results, list)
        ):
            raise MigrationError("history_response_invalid")
        calculated_pages = max(1, (total + HISTORY_PAGE_SIZE - 1) // HISTORY_PAGE_SIZE)
        if total_pages != calculated_pages:
            raise MigrationError("history_response_invalid")
        if expected_total is None:
            expected_total, expected_pages = total, total_pages
        elif (total, total_pages) != (expected_total, expected_pages):
            raise MigrationError("history_response_invalid")
        expected_count = HISTORY_PAGE_SIZE if page < total_pages else max(0, total - (page - 1) * HISTORY_PAGE_SIZE)
        if len(results) != expected_count:
            raise MigrationError("history_response_invalid")
        for event in results:
            if (
                not isinstance(event, dict)
                or "watched_at" not in event
                or event.get("completed") is not True
                or not isinstance(event.get("media"), dict)
            ):
                raise MigrationError("history_response_invalid")
            media = event["media"]
            if media.get("type") != "episode":
                raise MigrationError("history_response_invalid")
            tmdb_id = media.get("show_tmdb_id")
            season = media.get("season_number")
            number = media.get("episode_number")
            if not _is_int(tmdb_id) or tmdb_id <= 0 or not _is_int(season) or season < 0 or not _is_int(number) or number <= 0:
                raise MigrationError("history_response_invalid")
            if season == 0:
                continue
            key = (tmdb_id, season, number)
            if key in history:
                raise MigrationError("history_actual_duplicate")
            history[key] = _canonical_utc(event.get("watched_at"))
        if page == total_pages:
            break
        page += 1
    if expected_total is None:
        raise MigrationError("history_response_invalid")
    return history


def _read_next_up(transport: object, api_key: str) -> list[dict[str, int]]:
    _, value = _request_json(
        transport,
        "GET",
        "/history/next-up?include_hidden=true",
        _api_headers(api_key),
    )
    if not isinstance(value, dict) or not isinstance(value.get("next_up"), list) or len(value["next_up"]) > MAX_NEXT_UP_ITEMS:
        raise MigrationError("next_up_response_invalid")
    output: list[dict[str, int]] = []
    seen: set[tuple[int, int, int, int]] = set()
    seen_shows: set[int] = set()
    seen_episodes: set[int] = set()
    for item in value["next_up"]:
        if not isinstance(item, dict) or item.get("type") != "episode":
            raise MigrationError("next_up_response_invalid")
        key = (item.get("show_tmdb_id"), item.get("tmdb_id"), item.get("season_number"), item.get("episode_number"))
        if (
            not all(_is_int(part) and part > 0 for part in key)
            or key in seen
            or key[0] in seen_shows
            or key[1] in seen_episodes
        ):
            raise MigrationError("next_up_response_invalid")
        seen.add(key)
        seen_shows.add(key[0])
        seen_episodes.add(key[1])
        output.append(
            {
                "tmdbId": key[0],
                "tmdbEpisodeId": key[1],
                "seasonNumber": key[2],
                "episodeNumber": key[3],
            }
        )
    return sorted(output, key=lambda item: (item["tmdbId"], item["seasonNumber"], item["episodeNumber"]))


def _multipart_import(archive: bytes) -> tuple[bytes, str]:
    boundary = "----scrob-migration-v1-boundary"
    pieces: list[bytes] = []
    fields = {
        "watched": "true",
        "ratings": "false",
        "collection": "false",
        "lists": "false",
        "comments": "false",
        "api_keys": "false",
        "media_connections": "false",
        "scrobble_connections": "false",
        "connections": "false",
    }
    for name, value in fields.items():
        pieces.append(
            f'--{boundary}\r\nContent-Disposition: form-data; name="{name}"\r\n\r\n{value}\r\n'.encode("ascii")
        )
    pieces.append(
        f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="scrob-tv-migration.zip"\r\nContent-Type: application/zip\r\n\r\n'.encode("ascii")
    )
    pieces.append(archive)
    pieces.append(f"\r\n--{boundary}--\r\n".encode("ascii"))
    return b"".join(pieces), f"multipart/form-data; boundary={boundary}"


def _submit_import(transport: object, token: TokenSecret, archive: bytes) -> int:
    body, content_type = _multipart_import(archive)
    _, value = _request_json(
        transport,
        "POST",
        "/export/import",
        _bearer_headers(token),
        body=body,
        content_type=content_type,
    )
    if not isinstance(value, dict) or value.get("status") != "started" or not _is_int(value.get("job_id")) or value["job_id"] <= 0:
        raise MigrationError("import_response_invalid")
    return value["job_id"]


def _poll_import(
    transport: object,
    token: TokenSecret,
    job_id: int,
    *,
    sleep_fn: Callable[[float], None],
) -> None:
    for poll in range(MAX_IMPORT_POLLS):
        _, value = _request_json(transport, "GET", "/sync/status", _bearer_headers(token))
        if not isinstance(value, list) or len(value) > 20:
            raise MigrationError("import_status_invalid")
        jobs = [job for job in value if isinstance(job, dict) and job.get("id") == job_id]
        if len(jobs) > 1:
            raise MigrationError("import_status_invalid")
        if len(jobs) == 1:
            job = jobs[0]
            if job.get("job_type") != "import" or job.get("source") != "manual":
                raise MigrationError("import_status_invalid")
            status = job.get("status")
            if status == "completed":
                stats = job.get("stats")
                if (
                    not _is_int(job.get("errors"))
                    or job["errors"] != 0
                    or not isinstance(stats, dict)
                    or not _is_int(stats.get("errors"))
                    or stats["errors"] != 0
                ):
                    raise MigrationError("import_failed")
                return
            if status in {"failed", "cancelled"}:
                raise MigrationError("import_failed")
            if status not in {"pending", "running"}:
                raise MigrationError("import_status_invalid")
        if poll + 1 < MAX_IMPORT_POLLS:
            sleep_fn(IMPORT_POLL_SECONDS)
    raise MigrationError("import_status_unknown")


def _add_missing_membership(
    transport: object,
    token: TokenSecret,
    api_key: str,
    list_id: int,
    missing: set[int],
) -> None:
    for tmdb_id in sorted(missing):
        body = json.dumps({"tmdb_id": tmdb_id, "media_type": "series"}, separators=(",", ":")).encode("utf-8")
        try:
            _request_json(
                transport,
                "POST",
                f"/lists/{list_id}/items",
                _bearer_headers(token),
                body=body,
                content_type="application/json",
                expected_statuses={201},
            )
        except MigrationError as error:
            if str(error) != "http_request_rejected":
                raise
            current = _read_target_membership(transport, api_key, list_id)
            if tmdb_id not in current:
                raise MigrationError("target_list_apply_failed") from None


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
    payload = (json.dumps(value, ensure_ascii=True, separators=(",", ":"), sort_keys=False) + "\n").encode("utf-8")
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


def apply_migration(
    archive_path: Path | str,
    environment_path: Path | str,
    evidence_path: Path | str,
    *,
    build_report_path: Path | str | None = None,
    transport: object | None = None,
    sleep_fn: Callable[[float], None] = time.sleep,
) -> dict[str, object]:
    archive_file = Path(archive_path)
    environment_file = Path(environment_path)
    evidence_file = Path(evidence_path)
    build_report_file = Path(build_report_path) if build_report_path is not None else archive_file.with_name("build-report.json")
    if (
        _same_target(evidence_file, archive_file)
        or _same_target(evidence_file, environment_file)
        or _same_target(evidence_file, build_report_file)
    ):
        raise MigrationError("output_target_unsafe")
    _assert_safe_output(evidence_file)
    expected_membership, expected_history, archive = _read_expected_archive(archive_file)
    _read_build_report(build_report_file, archive)
    config = _read_env(environment_file)
    base_url = _validate_base_url(
        config["SCROB_BASE_URL"],
        config["SCROB_ALLOW_PRIVATE_HTTP"] == "true",
    )
    active_transport = transport or SafeHttpTransport(base_url)
    token: TokenSecret | None = None
    try:
        token = _login(active_transport, config["SCROB_USERNAME"], config["SCROB_PASSWORD"])
        list_id = _find_or_create_target_list(active_transport, token)
        actual_membership = _read_target_membership(active_transport, config["SCROB_API_KEY"], list_id)
        if not actual_membership.issubset(expected_membership):
            raise MigrationError("membership_preflight_mismatch")
        actual_history = _read_history(active_transport, config["SCROB_API_KEY"])
        if any(key not in expected_history or expected_history[key] != watched_at for key, watched_at in actual_history.items()):
            raise MigrationError("history_preflight_mismatch")

        job_id = _submit_import(active_transport, token, archive)
        _poll_import(active_transport, token, job_id, sleep_fn=sleep_fn)
        _add_missing_membership(
            active_transport,
            token,
            config["SCROB_API_KEY"],
            list_id,
            expected_membership - actual_membership,
        )

        final_membership = _read_target_membership(active_transport, config["SCROB_API_KEY"], list_id)
        if final_membership != expected_membership:
            raise MigrationError("membership_postcondition_mismatch")
        final_history = _read_history(active_transport, config["SCROB_API_KEY"])
        if final_history != expected_history:
            raise MigrationError("history_postcondition_mismatch")
        next_up = _read_next_up(active_transport, config["SCROB_API_KEY"])
        evidence = {
            "contractVersion": "scrob-migration-evidence-v1",
            "listId": list_id,
            "membership": sorted(final_membership),
            "history": [
                {
                    "tmdbId": tmdb_id,
                    "seasonNumber": season,
                    "episodeNumber": episode,
                    "watchedAt": watched_at,
                }
                for (tmdb_id, season, episode), watched_at in sorted(final_history.items())
            ],
            "nextUp": next_up,
            "counts": {
                "membership": len(final_membership),
                "history": len(final_history),
                "nextUp": len(next_up),
            },
        }
        _atomic_write(evidence_file, evidence)
        return {"status": "applied", "counts": evidence["counts"]}
    finally:
        if token is not None:
            token.clear()
        config.clear()


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Apply a protected Scrob TV migration archive.")
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--build-report", required=True, type=Path)
    parser.add_argument("--env-file", required=True, type=Path)
    parser.add_argument("--evidence", required=True, type=Path)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        result = apply_migration(
            args.archive,
            args.env_file,
            args.evidence,
            build_report_path=args.build_report,
        )
    except MigrationError as error:
        print(f"error={error}", file=sys.stderr)
        return 1
    counts = result["counts"]
    print(f"status=applied membership={counts['membership']} history={counts['history']} next_up={counts['nextUp']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
