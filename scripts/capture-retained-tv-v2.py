#!/usr/bin/env python3
"""Capture the validated current schema-v2 TV export before v3 cutover."""

from __future__ import annotations

import argparse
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
from pathlib import Path
from urllib.parse import urlsplit


PRIVATE_MODE = 0o600
MAX_ENV_BYTES = 64 * 1024
MAX_RESPONSE_BYTES = 64 * 1024 * 1024
MAX_JSON_DEPTH = 64
MAX_JSON_ITEMS = 1_000_000
ENV_KEYS = {
    "WATCHLIST_BASE_URL",
    "WATCHLIST_SYNC_KEY",
    "WATCHLIST_ALLOW_PRIVATE_HTTP",
}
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
    """A stable, deliberately redacted capture failure."""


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


def _is_private_mode(mode: int) -> bool:
    return stat.S_IMODE(mode) == (0o666 if os.name == "nt" else PRIVATE_MODE)


def _is_private_directory_mode(mode: int) -> bool:
    return stat.S_IMODE(mode) == 0o700


def _metadata_owned(metadata: os.stat_result) -> bool:
    return not hasattr(os, "geteuid") or metadata.st_uid in {0, os.geteuid()}


def _private_file_metadata_is_safe(metadata: os.stat_result) -> bool:
    return (
        stat.S_ISREG(metadata.st_mode)
        and not stat.S_ISLNK(metadata.st_mode)
        and metadata.st_nlink == 1
        and _is_private_mode(metadata.st_mode)
        and _metadata_owned(metadata)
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
    if not _metadata_owned(metadata):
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
    if set(values) != ENV_KEYS or values["WATCHLIST_ALLOW_PRIVATE_HTTP"] not in {"true", "false"}:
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
        try:
            address = ipaddress.ip_address(parsed.hostname)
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
    """Direct transport with no proxy, redirect, cookie, or ambient credential use."""

    def __init__(self, base_url: str, timeouts: TimeoutPolicy | None = None):
        self._parsed = urlsplit(base_url)
        self._timeouts = timeouts or TimeoutPolicy()

    def request(self, method: str, path: str, headers: dict[str, str], body=None, content_type=None) -> HttpResponse:
        if method != "GET" or path != "/api/export/tv/sync-state":
            raise MigrationError("http_request_invalid")
        deadline = time.monotonic() + self._timeouts.total
        connection: http.client.HTTPConnection | None = None
        try:
            timeout = min(self._timeouts.connect, max(0.001, deadline - time.monotonic()))
            if self._parsed.scheme == "https":
                connection = http.client.HTTPSConnection(
                    self._parsed.hostname,
                    self._parsed.port,
                    timeout=timeout,
                    context=ssl.create_default_context(),
                )
            else:
                connection = http.client.HTTPConnection(self._parsed.hostname, self._parsed.port, timeout=timeout)
            connection.request("GET", path, headers={"Accept": "application/json", "Connection": "close", **headers})
            response = connection.getresponse()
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


def _unique_object(pairs: list[tuple[str, object]]) -> dict[str, object]:
    result: dict[str, object] = {}
    for key, value in pairs:
        if key in result:
            raise MigrationError("capture_json_malformed")
        result[key] = value
    return result


def _reject_nonfinite(_: str) -> object:
    raise MigrationError("capture_json_malformed")


def _walk_json(value: object, depth: int = 0) -> int:
    if depth > MAX_JSON_DEPTH:
        raise MigrationError("capture_json_too_complex")
    if isinstance(value, dict):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value.values())
    elif isinstance(value, list):
        total = len(value) + sum(_walk_json(item, depth + 1) for item in value)
    else:
        total = 1
    if total > MAX_JSON_ITEMS:
        raise MigrationError("capture_json_too_complex")
    return total


def _parse_response(response: HttpResponse) -> dict[str, object]:
    if 300 <= response.status <= 399:
        raise MigrationError("http_redirect_rejected")
    if response.status != 200:
        raise MigrationError("http_request_rejected")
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
    except (UnicodeDecodeError, json.JSONDecodeError):
        raise MigrationError("capture_json_malformed") from None
    _walk_json(value)
    if not isinstance(value, dict):
        raise MigrationError("capture_envelope_rejected")
    return value


def _string_list(value: object) -> bool:
    return isinstance(value, list) and all(isinstance(item, str) for item in value)


def _validate_envelope(value: dict[str, object]) -> None:
    if value.get("schemaVersion") != "2":
        raise MigrationError("capture_schema_rejected")
    destination = value.get("destinationSync")
    plex = value.get("plexHistory")
    if (
        set(value) != TOP_LEVEL_KEYS
        or not isinstance(value.get("generationId"), str)
        or not value["generationId"]
        or not isinstance(value.get("publishedAt"), str)
        or not value["publishedAt"]
        or not isinstance(value.get("generatedAt"), str)
        or not value["generatedAt"]
        or not isinstance(value.get("kind"), str)
        or not value["kind"]
        or type(value.get("mutationCapable")) is not bool
        or not isinstance(destination, dict)
        or set(destination) != {"capable", "blockers"}
        or type(destination.get("capable")) is not bool
        or not _string_list(destination.get("blockers"))
        or not _string_list(value.get("healthReasons"))
        or not isinstance(plex, dict)
        or set(plex) != PLEX_HISTORY_KEYS
        or type(plex.get("capable")) is not bool
        or type(plex.get("bootstrapComplete")) is not bool
        or not isinstance(value.get("shows"), list)
        or not isinstance(value.get("cleanupAuthorizations"), list)
        or value["cleanupAuthorizations"]
    ):
        raise MigrationError("capture_envelope_rejected")


def _assert_safe_output(path: Path) -> None:
    try:
        parent = path.parent.lstat()
    except OSError:
        raise MigrationError("output_directory_unsafe") from None
    if (
        not stat.S_ISDIR(parent.st_mode)
        or stat.S_ISLNK(parent.st_mode)
        or (os.name != "nt" and not _is_private_directory_mode(parent.st_mode))
        or not _metadata_owned(parent)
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
        or not _metadata_owned(metadata)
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
    payload = (json.dumps(value, ensure_ascii=True, separators=(",", ":"), sort_keys=True) + "\n").encode("utf-8")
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


def capture_retained_v2(
    environment_path: Path | str,
    output_path: Path | str,
    *,
    transport: object | None = None,
) -> dict[str, str]:
    environment_file = Path(environment_path)
    output_file = Path(output_path)
    if _same_target(environment_file, output_file):
        raise MigrationError("output_target_unsafe")
    _assert_safe_output(output_file)
    config = _read_env(environment_file)
    try:
        base_url = _validate_base_url(
            config["WATCHLIST_BASE_URL"],
            config["WATCHLIST_ALLOW_PRIVATE_HTTP"] == "true",
        )
        active_transport = transport or SafeHttpTransport(base_url)
        try:
            response = active_transport.request(
                "GET",
                "/api/export/tv/sync-state",
                {"X-Watchlist-Sync-Key": config["WATCHLIST_SYNC_KEY"]},
            )
        except MigrationError:
            raise
        except TimeoutError:
            raise MigrationError("http_timeout") from None
        except Exception:
            raise MigrationError("http_unavailable") from None
        value = _parse_response(response)
        _validate_envelope(value)
        _atomic_write(output_file, value)
        return {"status": "captured"}
    finally:
        config.clear()


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Capture the protected retained schema-v2 TV export.")
    parser.add_argument("--env-file", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        capture_retained_v2(args.env_file, args.output)
    except MigrationError as error:
        print(f"error={error}", file=sys.stderr)
        return 1
    print("status=captured")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
