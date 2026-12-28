from __future__ import annotations

import importlib.util
import hashlib
import io
import json
import os
import stat
import zipfile
from pathlib import Path
from types import ModuleType
from urllib.parse import parse_qs

import pytest


ROOT = Path(__file__).resolve().parents[1]
SCRIPTS = ROOT / "scripts"
PRIVATE_MODE = 0o600
OBSERVED_PRIVATE_MODE = 0o666 if os.name == "nt" else PRIVATE_MODE


def load_script(name: str) -> ModuleType:
    path = SCRIPTS / name
    spec = importlib.util.spec_from_file_location(name.replace("-", "_"), path)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def protect(path: Path) -> Path:
    path.chmod(PRIVATE_MODE)
    return path


def write_json(path: Path, value: object) -> Path:
    path.write_text(json.dumps(value), encoding="utf-8")
    return protect(path)


def availability() -> dict:
    return {
        "state": "unknown",
        "region": "PL",
        "fetchedAt": None,
        "link": "https://private.invalid/provider",
        "offers": [],
    }


def episode(
    season: int,
    number: int,
    *,
    watched: bool,
    watched_at: str | None,
    trakt_episode_id: int = 9001,
) -> dict:
    return {
        "traktEpisodeId": trakt_episode_id,
        "seasonNumber": season,
        "episodeNumber": number,
        "tvdbId": 8001,
        "title": "PRIVATE EPISODE TITLE",
        "firstAired": "2026-01-01T00:00:00Z",
        "aired": True,
        "watched": watched,
        "lastWatchedAt": watched_at,
        "plexRatingKey": None,
        "watchedByConfiguredPlexAccount": None,
        "plexLastViewedAt": None,
    }


def show(
    tmdb_id: int | None,
    *,
    in_watchlist: bool = True,
    identity_status: str = "verified",
    episodes: list[dict] | None = None,
    trakt_id: int = 7001,
) -> dict:
    eps = episodes or []
    seasons: list[dict] = []
    for season_number in sorted({item.get("seasonNumber") for item in eps if isinstance(item, dict)}):
        season_eps = [item for item in eps if item.get("seasonNumber") == season_number]
        seasons.append(
            {
                "seasonNumber": season_number,
                "aired": len(season_eps),
                "completed": sum(item.get("watched") is True for item in season_eps),
                "monitoredDesired": False,
                "searchAiredUnwatchedEpisodes": [],
                "cleanupState": "not_authorized",
                "polandAvailability": availability(),
                "episodes": season_eps,
            }
        )
    return {
        "traktId": trakt_id,
        "tvdbId": 8000,
        "tmdbId": tmdb_id,
        "imdbId": "tt0000001",
        "title": "PRIVATE SHOW TITLE",
        "year": 2026,
        "identityStatus": identity_status,
        "inTraktWatchlist": in_watchlist,
        "lifecycleState": "active",
        "lifecycleVersion": 1,
        "traktStatus": "returning series",
        "aired": len(eps),
        "completed": sum(item.get("watched") is True for item in eps),
        "lastWatchedEpisode": next((item for item in reversed(eps) if item.get("watched")), None),
        "nextEpisode": None,
        "sonarrDesired": False,
        "sonarrMonitoredDesired": False,
        "plexWatchlistDesired": False,
        "seasons": seasons,
        "polandAvailability": availability(),
        "blockers": ["phase_1_read_only"],
    }


def schema_v2(shows: list[dict]) -> dict:
    return {
        "schemaVersion": "2",
        "generationId": "generation-private",
        "publishedAt": "2026-08-01T00:00:00Z",
        "generatedAt": "2026-08-01T00:00:00Z",
        "kind": "scheduled_full",
        "mutationCapable": False,
        "destinationSync": {"capable": True, "blockers": []},
        "healthReasons": ["worker_tv_mutation_disabled"],
        "plexHistory": {
            "capable": False,
            "bootstrapComplete": False,
            "machineIdentifier": None,
            "accountId": None,
            "librarySectionId": None,
            "librarySectionTitle": None,
            "collectedAt": None,
            "watermark": None,
        },
        "shows": shows,
        "cleanupAuthorizations": [],
    }


class CaptureTransport:
    def __init__(self, module: ModuleType, payload: object):
        self.module = module
        self.payload = payload
        self.mode: str | None = None
        self.requests: list[tuple[str, str, dict[str, str]]] = []

    def request(self, method: str, path: str, headers: dict[str, str], body=None, content_type=None):
        self.requests.append((method, path, dict(headers)))
        if self.mode == "redirect":
            return self.module.HttpResponse(302, "text/plain", b"PRIVATE REDIRECT URI")
        if self.mode == "oversize":
            return self.module.HttpResponse(200, "application/json", b" " * (self.module.MAX_RESPONSE_BYTES + 1))
        if self.mode == "duplicate":
            return self.module.HttpResponse(200, "application/json", b'{"schemaVersion":"2","schemaVersion":"2"}')
        if self.mode == "nonfinite":
            return self.module.HttpResponse(200, "application/json", b'{"schemaVersion":"2","value":NaN}')
        if self.mode == "malformed":
            return self.module.HttpResponse(200, "application/json", b"{not-json")
        if self.mode == "timeout":
            raise TimeoutError("PRIVATE CAPTURE URI")
        return self.module.HttpResponse(200, "application/json", json.dumps(self.payload).encode("utf-8"))


def write_capture_env(path: Path, *, base_url: str = "https://watchlist.invalid", extra: str = "") -> Path:
    path.write_text(
        f"WATCHLIST_BASE_URL={base_url}\n"
        "WATCHLIST_SYNC_KEY=PRIVATE_CAPTURE_KEY\n"
        "WATCHLIST_ALLOW_PRIVATE_HTTP=false\n"
        + extra,
        encoding="utf-8",
    )
    return protect(path)


def test_capture_retained_v2_uses_protected_header_and_atomic_canonical_output(
    tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    payload = schema_v2([show(101)])
    env_file = write_capture_env(tmp_path / "capture.env")
    output = tmp_path / "retained-v2.json"
    transport = CaptureTransport(capture, payload)

    result = capture.capture_retained_v2(env_file, output, transport=transport)

    assert result == {"status": "captured"}
    assert transport.requests == [
        (
            "GET",
            "/api/export/tv/sync-state",
            {"X-Watchlist-Sync-Key": "PRIVATE_CAPTURE_KEY"},
        )
    ]
    assert json.loads(output.read_text(encoding="utf-8")) == payload
    assert output.read_bytes().endswith(b"\n")
    assert stat.S_IMODE(output.stat().st_mode) == OBSERVED_PRIVATE_MODE
    captured = capsys.readouterr()
    for secret in ("PRIVATE_CAPTURE_KEY", "watchlist.invalid", "PRIVATE SHOW TITLE", "generation-private", "101"):
        assert secret not in captured.out + captured.err


@pytest.mark.parametrize("mode", ["redirect", "oversize", "duplicate", "nonfinite", "malformed", "timeout"])
def test_capture_retained_v2_rejects_unsafe_or_malformed_responses_before_write(tmp_path: Path, mode: str) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    env_file = write_capture_env(tmp_path / "capture.env")
    output = tmp_path / "retained-v2.json"
    transport = CaptureTransport(capture, schema_v2([]))
    transport.mode = mode

    with pytest.raises(capture.MigrationError) as error:
        capture.capture_retained_v2(env_file, output, transport=transport)

    assert not output.exists()
    assert "PRIVATE" not in str(error.value)


def test_capture_retained_v2_rejects_v3_or_invalid_current_envelope(tmp_path: Path) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    env_file = write_capture_env(tmp_path / "capture.env")
    output = tmp_path / "retained-v2.json"
    payload = schema_v2([])
    payload["schemaVersion"] = "3"
    transport = CaptureTransport(capture, payload)

    with pytest.raises(capture.MigrationError, match="^capture_schema_rejected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)

    payload = schema_v2([])
    payload["generationId"] = ""
    transport.payload = payload
    with pytest.raises(capture.MigrationError, match="^capture_envelope_rejected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)
    assert not output.exists()


def test_capture_retained_v2_requires_protected_env_and_safe_output(tmp_path: Path) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    env_file = write_capture_env(tmp_path / "capture.env")
    output = tmp_path / "retained-v2.json"
    transport = CaptureTransport(capture, schema_v2([]))
    env_file.chmod(0o400 if os.name == "nt" else 0o644)

    with pytest.raises(capture.MigrationError, match="^environment_file_unprotected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)

    protect(env_file)
    output.write_text("preserve", encoding="utf-8")
    os.link(output, tmp_path / "output-peer.json")
    with pytest.raises(capture.MigrationError, match="^output_target_unsafe$"):
        capture.capture_retained_v2(env_file, output, transport=transport)
    assert transport.requests == []
    assert output.read_text(encoding="utf-8") == "preserve"


@pytest.mark.skipif(os.name == "nt", reason="POSIX output mode contract")
@pytest.mark.parametrize("mode", [0o640, 0o644])
def test_capture_rejects_preexisting_nonprivate_output_before_http(tmp_path: Path, mode: int) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    env_file = write_capture_env(tmp_path / "capture.env")
    output = tmp_path / "retained-v2.json"
    output.write_text("preserve", encoding="utf-8")
    output.chmod(mode)
    transport = CaptureTransport(capture, schema_v2([]))

    with pytest.raises(capture.MigrationError, match="^output_target_unsafe$"):
        capture.capture_retained_v2(env_file, output, transport=transport)

    assert transport.requests == []
    assert output.read_text(encoding="utf-8") == "preserve"


def test_capture_retained_v2_rejects_symlink_environment(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    real_env = write_capture_env(tmp_path / "capture-real.env")
    linked_env = tmp_path / "capture.env"
    try:
        linked_env.symlink_to(real_env)
    except OSError:
        original_lstat = Path.lstat

        class SymlinkStat:
            st_mode = stat.S_IFLNK | 0o777
            st_nlink = 1
            st_uid = 0

        monkeypatch.setattr(
            Path,
            "lstat",
            lambda path: SymlinkStat() if path == linked_env else original_lstat(path),
        )
    transport = CaptureTransport(capture, schema_v2([]))

    with pytest.raises(capture.MigrationError, match="^environment_file_unsafe$"):
        capture.capture_retained_v2(linked_env, tmp_path / "retained-v2.json", transport=transport)

    assert transport.requests == []


def test_capture_retained_v2_rejects_extra_env_and_nonliteral_private_http(tmp_path: Path) -> None:
    capture = load_script("capture-retained-tv-v2.py")
    output = tmp_path / "retained-v2.json"
    transport = CaptureTransport(capture, schema_v2([]))
    env_file = write_capture_env(tmp_path / "capture.env", extra="EXTRA_SECRET=no\n")
    with pytest.raises(capture.MigrationError, match="^environment_key_rejected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)

    env_file = write_capture_env(tmp_path / "capture.env", base_url="http://localhost:5000")
    env_file.write_text(
        env_file.read_text(encoding="utf-8").replace("WATCHLIST_ALLOW_PRIVATE_HTTP=false", "WATCHLIST_ALLOW_PRIVATE_HTTP=true"),
        encoding="utf-8",
    )
    protect(env_file)
    with pytest.raises(capture.MigrationError, match="^http_endpoint_rejected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)

    env_file = write_capture_env(tmp_path / "capture.env", base_url="http://169.254.169.254:5000")
    env_file.write_text(
        env_file.read_text(encoding="utf-8").replace("WATCHLIST_ALLOW_PRIVATE_HTTP=false", "WATCHLIST_ALLOW_PRIVATE_HTTP=true"),
        encoding="utf-8",
    )
    protect(env_file)
    with pytest.raises(capture.MigrationError, match="^http_endpoint_rejected$"):
        capture.capture_retained_v2(env_file, output, transport=transport)
    assert transport.requests == []


def read_zip(path: Path) -> tuple[list[str], dict[str, object]]:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        values = {
            name: json.loads(archive.read(name).decode("utf-8"))
            for name in names
        }
    return names, values


def rename_zip_member(path: Path, old_name: str, new_name: str) -> None:
    with zipfile.ZipFile(path) as source:
        entries = [(new_name if info.filename == old_name else info.filename, source.read(info)) for info in source.infolist()]
    replacement = path.with_suffix(".replacement.zip")
    with zipfile.ZipFile(replacement, "w") as target:
        for name, payload in entries:
            target.writestr(name, payload)
    os.replace(replacement, path)
    protect(path)


def replace_zip_member(path: Path, target_name: str, replacement_payload: bytes) -> None:
    with zipfile.ZipFile(path) as source:
        entries = [
            (info.filename, replacement_payload if info.filename == target_name else source.read(info))
            for info in source.infolist()
        ]
    replacement = path.with_suffix(".replacement.zip")
    with zipfile.ZipFile(replacement, "w") as target:
        for name, payload in entries:
            target.writestr(name, payload)
    os.replace(replacement, path)
    protect(path)


def build_archive(tmp_path: Path, payload: dict | None = None) -> tuple[ModuleType, Path, Path]:
    builder = load_script("build-scrob-migration.py")
    source = write_json(
        tmp_path / "retained-schema-v2.json",
        payload
        or schema_v2(
            [
                show(
                    101,
                    episodes=[
                        episode(1, 1, watched=True, watched_at="2026-01-02T03:04:05Z"),
                        episode(1, 2, watched=True, watched_at=None, trakt_episode_id=9002),
                    ],
                )
            ]
        ),
    )
    archive = tmp_path / "migration.zip"
    report = tmp_path / "build-report.json"
    builder.build_migration(source, archive, report)
    return builder, archive, report


def test_builds_scrob_accepted_identity_only_archive_deterministically(tmp_path: Path) -> None:
    payload = schema_v2(
        [
            show(
                202,
                episodes=[
                    episode(1, 2, watched=True, watched_at=None),
                    episode(1, 1, watched=True, watched_at="2026-01-01T12:30:00+00:00"),
                ],
            ),
            show(101, episodes=[]),
        ]
    )
    builder = load_script("build-scrob-migration.py")
    source = write_json(tmp_path / "source.json", payload)
    archive_a, report_a = tmp_path / "a.zip", tmp_path / "a.json"
    archive_b, report_b = tmp_path / "b.zip", tmp_path / "b.json"

    builder.build_migration(source, archive_a, report_a)
    builder.build_migration(source, archive_b, report_b)

    assert archive_a.read_bytes() == archive_b.read_bytes()
    names, values = read_zip(archive_a)
    assert names == ["user-profile.json", "lists-watchlist.json", "watched-history-1.json"]
    assert values["user-profile.json"] == {}
    assert values["lists-watchlist.json"] == [
        {"type": "show", "show": {"ids": {"tmdb": 101}}},
        {"type": "show", "show": {"ids": {"tmdb": 202}}},
    ]
    assert values["watched-history-1.json"] == [
        {
            "watched_at": "2026-01-01T12:30:00Z",
            "type": "episode",
            "episode": {"season": 1, "number": 1},
            "show": {"ids": {"tmdb": 202}},
        },
        {
            "watched_at": None,
            "type": "episode",
            "episode": {"season": 1, "number": 2},
            "show": {"ids": {"tmdb": 202}},
        },
    ]
    for info in zipfile.ZipFile(archive_a).infolist():
        assert info.date_time == (1980, 1, 1, 0, 0, 0)
        assert stat.S_IMODE(info.external_attr >> 16) == PRIVATE_MODE
    assert stat.S_IMODE(archive_a.stat().st_mode) == OBSERVED_PRIVATE_MODE
    assert stat.S_IMODE(report_a.stat().st_mode) == OBSERVED_PRIVATE_MODE
    report_value = json.loads(report_a.read_text(encoding="utf-8"))
    assert report_value["archiveSha256"] == hashlib.sha256(archive_a.read_bytes()).hexdigest()
    assert report_a.read_bytes() == report_b.read_bytes()


@pytest.mark.parametrize("failure_phase", ["archive", "final-report"])
def test_build_failure_leaves_pending_report_that_blocks_apply_before_http(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    failure_phase: str,
) -> None:
    builder = load_script("build-scrob-migration.py")
    apply_module = load_script("apply-scrob-migration.py")
    _, archive, report = build_archive(tmp_path, schema_v2([show(101)]))
    old_archive = archive.read_bytes()
    source = write_json(tmp_path / "replacement-source.json", schema_v2([show(202)]))
    original_write = builder._atomic_write
    report_writes = 0

    def faulted_write(path: Path, payload: bytes) -> None:
        nonlocal report_writes
        if Path(path) == report:
            report_writes += 1
        if failure_phase == "archive" and Path(path) == archive:
            raise builder.MigrationError("output_publish_failed")
        if failure_phase == "final-report" and Path(path) == report and report_writes == 2:
            raise builder.MigrationError("output_publish_failed")
        original_write(path, payload)

    monkeypatch.setattr(builder, "_atomic_write", faulted_write)
    with pytest.raises(builder.MigrationError, match="^output_publish_failed$"):
        builder.build_migration(source, archive, report)

    pending = json.loads(report.read_text(encoding="utf-8"))
    assert pending == {"contractVersion": "scrob-migration-build-v1", "status": "pending"}
    assert stat.S_IMODE(report.stat().st_mode) == OBSERVED_PRIVATE_MODE
    assert all(material not in report.read_text(encoding="utf-8") for material in ("101", "202", "PRIVATE", "TITLE"))
    assert (archive.read_bytes() == old_archive) is (failure_phase == "archive")

    env_file = write_apply_env(tmp_path / "scrob.env")
    transport = StatefulScrobTransport(apply_module, {101}, {})
    with pytest.raises(apply_module.MigrationError, match="^build_report_invalid$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "evidence.json", transport=transport)
    assert transport.requests == []


def test_apply_rejects_equal_count_archive_with_stale_build_report_before_http(tmp_path: Path) -> None:
    apply_module = load_script("apply-scrob-migration.py")
    _, archive, report = build_archive(tmp_path, schema_v2([show(101)]))
    stale_report = report.read_bytes()
    source = write_json(tmp_path / "replacement-source.json", schema_v2([show(202)]))
    load_script("build-scrob-migration.py").build_migration(source, archive, report)
    report.write_bytes(stale_report)
    protect(report)
    env_file = write_apply_env(tmp_path / "scrob.env")
    transport = StatefulScrobTransport(apply_module, {202}, {})

    with pytest.raises(apply_module.MigrationError, match="^build_report_mismatch$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "evidence.json", transport=transport)

    assert transport.requests == []


def test_build_collapses_duplicates_with_latest_known_timestamp(tmp_path: Path) -> None:
    rows = [
        episode(1, 1, watched=True, watched_at=None, trakt_episode_id=1),
        episode(1, 1, watched=True, watched_at="2026-01-01T00:00:00Z", trakt_episode_id=2),
        episode(1, 1, watched=True, watched_at="2026-02-01T00:00:00.123456Z", trakt_episode_id=3),
        episode(1, 2, watched=True, watched_at=None, trakt_episode_id=4),
        episode(1, 2, watched=True, watched_at=None, trakt_episode_id=5),
    ]
    _, archive, report = build_archive(tmp_path, schema_v2([show(101, episodes=rows)]))
    _, values = read_zip(archive)

    assert values["watched-history-1.json"] == [
        {
            "watched_at": "2026-02-01T00:00:00.123456Z",
            "type": "episode",
            "episode": {"season": 1, "number": 1},
            "show": {"ids": {"tmdb": 101}},
        },
        {
            "watched_at": None,
            "type": "episode",
            "episode": {"season": 1, "number": 2},
            "show": {"ids": {"tmdb": 101}},
        },
    ]
    assert json.loads(report.read_text(encoding="utf-8"))["reasonCounts"]["history_duplicate"] == 3


def test_build_orders_fractional_duplicate_timestamps_by_instant(tmp_path: Path) -> None:
    rows = [
        episode(1, 1, watched=True, watched_at="2026-01-01T00:00:00.100000Z", trakt_episode_id=1),
        episode(1, 1, watched=True, watched_at="2026-01-01T00:00:00Z", trakt_episode_id=2),
    ]

    _, archive, _ = build_archive(tmp_path, schema_v2([show(101, episodes=rows)]))
    _, values = read_zip(archive)

    assert values["watched-history-1.json"][0]["watched_at"] == "2026-01-01T00:00:00.100000Z"


def test_build_enforces_the_completed_episode_work_bound(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    builder = load_script("build-scrob-migration.py")
    monkeypatch.setattr(builder, "MAX_EPISODES", 1)
    source = write_json(
        tmp_path / "source.json",
        schema_v2(
            [
                show(
                    101,
                    episodes=[
                        episode(1, 1, watched=True, watched_at=None),
                        episode(1, 2, watched=True, watched_at=None),
                    ],
                )
            ]
        ),
    )

    with pytest.raises(builder.MigrationError, match="^input_shape_rejected$"):
        builder.build_migration(source, tmp_path / "out.zip", tmp_path / "report.json")

    assert not (tmp_path / "out.zip").exists()
    assert not (tmp_path / "report.json").exists()


def test_apply_bounds_cover_every_archive_the_builder_can_emit() -> None:
    builder = load_script("build-scrob-migration.py")
    apply_module = load_script("apply-scrob-migration.py")

    assert apply_module.MAX_MEMBERSHIP_ITEMS >= builder.MAX_SHOWS
    assert apply_module.MAX_HISTORY_ITEMS >= builder.MAX_EPISODES
    assert apply_module.MAX_HISTORY_PAGES * apply_module.HISTORY_PAGE_SIZE >= apply_module.MAX_HISTORY_ITEMS


def test_apply_enforces_archive_json_complexity_before_http(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    monkeypatch.setattr(apply_module, "MAX_JSON_ITEMS", 1)

    with pytest.raises(apply_module.MigrationError, match="^archive_invalid$"):
        apply_module.apply_migration(
            archive,
            env_file,
            tmp_path / "evidence.json",
            transport=transport,
            sleep_fn=lambda _: None,
        )

    assert transport.requests == []


@pytest.mark.parametrize("suffix", ["01", "0", "1" * 10000], ids=["leading-zero", "zero", "huge"])
def test_apply_rejects_noncanonical_or_unbounded_history_member_before_http(tmp_path: Path, suffix: str) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    rename_zip_member(archive, "watched-history-1.json", f"watched-history-{suffix}.json")

    with pytest.raises(apply_module.MigrationError, match="^archive_invalid$"):
        apply_module.apply_migration(
            archive,
            env_file,
            tmp_path / "evidence.json",
            transport=transport,
            sleep_fn=lambda _: None,
        )

    assert transport.requests == []


def test_apply_rejects_nonfinite_archive_and_http_json_before_mutation(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    replace_zip_member(archive, "lists-watchlist.json", b"[NaN]")
    with pytest.raises(apply_module.MigrationError, match="^archive_invalid$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "evidence.json", transport=transport)
    assert transport.requests == []

    report_case = tmp_path / "report-case"
    report_case.mkdir(mode=0o700)
    _, archive, report = build_archive(report_case)
    report.write_text(
        '{"contractVersion":"scrob-migration-build-v1","status":"built",'
        '"counts":NaN,"reasonCounts":{},"archiveSha256":"' + hashlib.sha256(archive.read_bytes()).hexdigest() + '"}',
        encoding="utf-8",
    )
    protect(report)
    with pytest.raises(apply_module.MigrationError, match="^build_report_invalid$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "report-evidence.json", transport=transport)
    assert transport.requests == []

    fresh = tmp_path / "fresh"
    fresh.mkdir(mode=0o700)
    _, archive, _ = build_archive(fresh)
    env_file = write_apply_env(tmp_path / "fresh.env")
    transport = StatefulScrobTransport(apply_module, {101}, {})
    transport.mode = "nonfinite"
    with pytest.raises(apply_module.MigrationError, match="^http_response_malformed$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "fresh-evidence.json", transport=transport)
    assert len(transport.requests) == 1


def test_build_skips_special_missing_malformed_unwatched_and_uncertain_rows(tmp_path: Path) -> None:
    malformed = episode(1, 4, watched=True, watched_at="2026-01-01T00:00:00Z")
    malformed["episodeNumber"] = 0
    invalid_timestamp = episode(1, 5, watched=True, watched_at="not-a-time")
    payload = schema_v2(
        [
            show(None, episodes=[episode(1, 1, watched=True, watched_at=None)]),
            show(102, identity_status="conflict", episodes=[episode(1, 1, watched=True, watched_at=None)]),
            show(
                103,
                episodes=[
                    episode(0, 1, watched=True, watched_at=None),
                    malformed,
                    invalid_timestamp,
                    episode(1, 6, watched=False, watched_at=None),
                ],
            ),
        ]
    )
    _, archive, report_path = build_archive(tmp_path, payload)

    _, values = read_zip(archive)
    assert values["lists-watchlist.json"] == [
        {"type": "show", "show": {"ids": {"tmdb": 103}}}
    ]
    assert values["watched-history-1.json"] == []
    reasons = json.loads(report_path.read_text(encoding="utf-8"))["reasonCounts"]
    assert reasons == {
        "episode_malformed_position": 1,
        "episode_not_completed": 1,
        "episode_special": 1,
        "episode_timestamp_invalid": 1,
        "show_identity_uncertain": 1,
        "show_tmdb_missing": 1,
    }


def test_build_skips_nonactive_watchlist_membership_with_stable_reason(tmp_path: Path) -> None:
    inactive = show(101, in_watchlist=True)
    inactive["lifecycleState"] = "source_removed"

    _, archive, report_path = build_archive(tmp_path, schema_v2([inactive]))
    _, values = read_zip(archive)

    assert values["lists-watchlist.json"] == []
    assert json.loads(report_path.read_text(encoding="utf-8"))["reasonCounts"] == {
        "watchlist_lifecycle_inconsistent": 1
    }


@pytest.mark.parametrize("schema_version", ["3", 2, None])
def test_build_never_accepts_non_string_schema_v2_input(tmp_path: Path, schema_version: object) -> None:
    builder = load_script("build-scrob-migration.py")
    payload = schema_v2([])
    payload["schemaVersion"] = schema_version
    source = write_json(tmp_path / "source.json", payload)

    with pytest.raises(builder.MigrationError, match="^input_schema_rejected$"):
        builder.build_migration(source, tmp_path / "out.zip", tmp_path / "report.json")

    assert not (tmp_path / "out.zip").exists()
    assert not (tmp_path / "report.json").exists()


def test_build_rejects_unprotected_input_and_unsafe_output_targets(tmp_path: Path) -> None:
    builder = load_script("build-scrob-migration.py")
    source = tmp_path / "source.json"
    source.write_text(json.dumps(schema_v2([])), encoding="utf-8")
    source.chmod(0o400 if os.name == "nt" else 0o644)
    with pytest.raises(builder.MigrationError, match="^input_file_unprotected$"):
        builder.build_migration(source, tmp_path / "out.zip", tmp_path / "report.json")

    protect(source)
    hardlink = tmp_path / "hardlink.zip"
    hardlink.write_bytes(b"old")
    protect(hardlink)
    os.link(hardlink, tmp_path / "hardlink-peer.zip")
    with pytest.raises(builder.MigrationError, match="^output_target_unsafe$"):
        builder.build_migration(source, hardlink, tmp_path / "report.json")


@pytest.mark.skipif(os.name == "nt", reason="POSIX output mode contract")
@pytest.mark.parametrize("target_name", ["migration.zip", "build-report.json"])
def test_build_rejects_preexisting_nonprivate_output_mode(tmp_path: Path, target_name: str) -> None:
    builder = load_script("build-scrob-migration.py")
    source = write_json(tmp_path / "source.json", schema_v2([]))
    archive = tmp_path / "migration.zip"
    report = tmp_path / "build-report.json"
    target = tmp_path / target_name
    target.write_bytes(b"preserve")
    target.chmod(0o640 if target_name.endswith(".zip") else 0o644)

    with pytest.raises(builder.MigrationError, match="^output_target_unsafe$"):
        builder.build_migration(source, archive, report)

    assert target.read_bytes() == b"preserve"


def test_build_rejects_nonfinite_input_json(tmp_path: Path) -> None:
    builder = load_script("build-scrob-migration.py")
    raw = json.dumps(schema_v2([])).replace('"mutationCapable": false', '"mutationCapable": NaN')
    source = tmp_path / "source.json"
    source.write_text(raw, encoding="utf-8")
    protect(source)

    with pytest.raises(builder.MigrationError, match="^input_json_malformed$"):
        builder.build_migration(source, tmp_path / "migration.zip", tmp_path / "build-report.json")


def test_build_rejects_any_output_collision_with_protected_input(tmp_path: Path) -> None:
    builder = load_script("build-scrob-migration.py")
    source = write_json(tmp_path / "retained-v2.json", schema_v2([show(101)]))

    with pytest.raises(builder.MigrationError, match="^output_target_unsafe$"):
        builder.build_migration(source, source, tmp_path / "report.json")

    with pytest.raises(builder.MigrationError, match="^output_target_unsafe$"):
        builder.build_migration(source, tmp_path / "migration.zip", source)


def test_build_redacts_archive_report_stdout_stderr_and_errors(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    builder = load_script("build-scrob-migration.py")
    source = write_json(tmp_path / "source.json", schema_v2([show(101)]))
    archive, report = tmp_path / "out.zip", tmp_path / "report.json"
    assert builder.main(["--input", str(source), "--archive", str(archive), "--report", str(report)]) == 0
    captured = capsys.readouterr()
    material = archive.read_bytes() + report.read_bytes() + captured.out.encode() + captured.err.encode()
    for secret in (b"PRIVATE SHOW TITLE", b"private.invalid", b"tt0000001", b"7001", b"8000"):
        assert secret not in material


class StatefulScrobTransport:
    def __init__(self, apply_module: ModuleType, expected_membership: set[int], expected_history: dict[tuple[int, int, int], str | None]):
        self.module = apply_module
        self.expected_membership = set(expected_membership)
        self.expected_history = dict(expected_history)
        self.membership: set[int] = set()
        self.history: dict[tuple[int, int, int], str | None] = {}
        self.lists: list[dict] = [self._list_summary(41)]
        self.list_id = 41
        self.import_posts = 0
        self.list_creates = 0
        self.item_posts = 0
        self.requests: list[tuple[str, str, dict[str, str]]] = []
        self.mode: str | None = None

    @staticmethod
    def _list_summary(list_id: int, *, privacy: str = "private", name: str = "TV Watchlist") -> dict:
        return {
            "id": list_id,
            "name": name,
            "description": None,
            "privacy_level": privacy,
            "item_count": 0,
            "created_at": "2026-08-01T00:00:00",
            "updated_at": "2026-08-01T00:00:00",
            "preview_posters": [],
        }

    def response(self, status: int, value: object, content_type: str = "application/json"):
        return self.module.HttpResponse(status, content_type, json.dumps(value).encode("utf-8"))

    def request(self, method: str, path: str, headers: dict[str, str], body: bytes | None = None, content_type: str | None = None):
        self.requests.append((method, path, dict(headers)))
        if self.mode == "timeout":
            raise TimeoutError("PRIVATE TOKEN URI")
        if self.mode == "redirect":
            return self.module.HttpResponse(302, "text/plain", b"https://private.invalid/secret")
        if self.mode == "oversize":
            return self.module.HttpResponse(200, "application/json", b" " * (self.module.MAX_RESPONSE_BYTES + 1))
        if self.mode == "malformed":
            return self.module.HttpResponse(200, "application/json", b"{not-json")
        if self.mode == "nonfinite":
            return self.module.HttpResponse(200, "application/json", b'{"value":Infinity}')
        if method == "POST" and path == "/auth/login":
            assert parse_qs((body or b"").decode()) == {"username": ["operator"], "password": ["PRIVATE_PASSWORD"]}
            return self.response(
                200,
                {"access_token": "PRIVATE_BEARER", "token_type": "bearer", "requires_2fa": False, "temp_token": None},
            )
        if method == "GET" and path == "/lists":
            return self.response(200, {"lists": self.lists})
        if method == "POST" and path == "/lists":
            self.list_creates += 1
            self.list_id = 41
            summary = self._list_summary(self.list_id)
            self.lists = [summary]
            return self.response(201, summary)
        if method == "GET" and path == f"/lists/{self.list_id}":
            items = [
                {
                    "id": index,
                    "list_id": self.list_id,
                    "added_at": "2026-08-01T00:00:00",
                    "sort_order": 0,
                    "notes": None,
                    "media": {
                        "id": 1000 + index,
                        "tmdb_id": tmdb_id,
                        "type": "series",
                        "title": "PRIVATE API TITLE",
                        "poster_path": None,
                        "backdrop_path": None,
                        "release_date": None,
                        "tmdb_rating": None,
                        "season_number": None,
                        "episode_number": None,
                        "adult": False,
                        "library": None,
                        "in_library": False,
                        "tvdb_sourced": False,
                    },
                }
                for index, tmdb_id in enumerate(sorted(self.membership), start=1)
            ]
            return self.response(
                200,
                {**self._list_summary(self.list_id), "item_count": len(items), "items": items, "is_owner": True},
            )
        if method == "POST" and path.startswith(f"/lists/{self.list_id}/items"):
            self.item_posts += 1
            data = json.loads((body or b"").decode())
            tmdb_id = data["tmdb_id"]
            if tmdb_id in self.membership:
                return self.response(409, {"detail": "Item already in list"})
            self.membership.add(tmdb_id)
            return self.response(201, {"id": self.item_posts})
        if method == "POST" and path == "/export/import":
            self.import_posts += 1
            assert b'name="watched"\r\n\r\ntrue' in (body or b"")
            assert b'name="lists"\r\n\r\nfalse' in (body or b"")
            self.history.update(self.expected_history)
            return self.response(200, {"status": "started", "job_id": 91, "message": "PRIVATE JOB MESSAGE"})
        if method == "GET" and path == "/sync/status":
            status = "failed" if self.mode == "import_failed" else "completed"
            stats_errors: object = False if self.mode == "boolean_import_errors" else 0
            return self.response(
                200,
                [
                    {
                        "id": 91,
                        "user_id": 1,
                        "source": "manual",
                        "status": status,
                        "total_items": len(self.expected_history),
                        "processed_items": len(self.expected_history),
                        "errors": 0,
                        "error_message": "PRIVATE ERROR BODY" if status == "failed" else None,
                        "stats": {"errors": stats_errors},
                        "warnings": None,
                        "connection_id": None,
                        "job_type": "import",
                        "created_at": "2026-08-01T00:00:00",
                        "updated_at": "2026-08-01T00:00:00",
                    }
                ],
            )
        if method == "GET" and path.startswith("/history?"):
            events = []
            for index, ((tmdb_id, season, number), watched_at) in enumerate(sorted(self.history.items()), start=1):
                events.append(
                    {
                        "id": index,
                        "media": {
                            "id": 2000 + index,
                            "tmdb_id": 3000 + index,
                            "type": "episode",
                            "title": "PRIVATE HISTORY TITLE",
                            "show_tmdb_id": tmdb_id,
                            "season_number": season,
                            "episode_number": number,
                        },
                        "user_id": 1,
                        "watched_at": watched_at,
                        "completed": True,
                    }
                )
            if self.mode == "history_missing_watched_at" and events:
                events[0].pop("watched_at")
            return self.response(
                200,
                {"page": 1, "page_size": 100, "total_results": len(events), "total_pages": 1, "results": events},
            )
        if method == "GET" and path == "/history/next-up?include_hidden=true":
            if self.mode in {"next_up_duplicate_show", "next_up_duplicate_episode"}:
                rows = [
                    {
                        "type": "episode",
                        "show_tmdb_id": 101,
                        "tmdb_id": 1001,
                        "season_number": 1,
                        "episode_number": 1,
                    },
                    {
                        "type": "episode",
                        "show_tmdb_id": 101 if self.mode == "next_up_duplicate_show" else 102,
                        "tmdb_id": 1002 if self.mode == "next_up_duplicate_show" else 1001,
                        "season_number": 1,
                        "episode_number": 2,
                    },
                ]
                return self.response(200, {"next_up": rows})
            return self.response(200, {"next_up": []})
        raise AssertionError(f"unexpected fake request: {method} {path}")


def write_apply_env(path: Path, *, extra: str = "") -> Path:
    path.write_text(
        "SCROB_BASE_URL=https://scrob.invalid\n"
        "SCROB_USERNAME=operator\n"
        "SCROB_PASSWORD=PRIVATE_PASSWORD\n"
        "SCROB_API_KEY=PRIVATE_API_KEY\n"
        "SCROB_ALLOW_PRIVATE_HTTP=false\n"
        + extra,
        encoding="utf-8",
    )
    return protect(path)


def apply_fixture(tmp_path: Path):
    apply_module = load_script("apply-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    env_file = tmp_path / "scrob.env"
    env_file.write_text(
        "SCROB_BASE_URL=https://scrob.invalid\n"
        "SCROB_USERNAME=operator\n"
        "SCROB_PASSWORD=PRIVATE_PASSWORD\n"
        "SCROB_API_KEY=PRIVATE_API_KEY\n"
        "SCROB_ALLOW_PRIVATE_HTTP=false\n",
        encoding="utf-8",
    )
    protect(env_file)
    expected_history = {
        (101, 1, 1): "2026-01-02T03:04:05Z",
        (101, 1, 2): None,
    }
    transport = StatefulScrobTransport(apply_module, {101}, expected_history)
    return apply_module, archive, env_file, transport


def test_apply_uses_pinned_routes_and_produces_identity_only_evidence(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = tmp_path / "evidence.json"

    result = apply_module.apply_migration(
        archive,
        env_file,
        evidence,
        transport=transport,
        sleep_fn=lambda _: None,
    )

    assert result["status"] == "applied"
    assert transport.membership == {101}
    assert transport.history == transport.expected_history
    assert transport.import_posts == 1
    assert transport.item_posts == 1
    assert [(method, path) for method, path, _ in transport.requests] == [
        ("POST", "/auth/login"),
        ("GET", "/lists"),
        ("GET", "/lists/41"),
        ("GET", "/history?page=1&page_size=100&type=episode"),
        ("POST", "/export/import"),
        ("GET", "/sync/status"),
        ("POST", "/lists/41/items"),
        ("GET", "/lists/41"),
        ("GET", "/history?page=1&page_size=100&type=episode"),
        ("GET", "/history/next-up?include_hidden=true"),
    ]
    assert all(
        headers.get("X-Api-Key") == "PRIVATE_API_KEY"
        for method, path, headers in transport.requests
        if method == "GET" and path.startswith(("/lists/41", "/history"))
    )
    evidence_text = evidence.read_text(encoding="utf-8")
    evidence_json = json.loads(evidence_text)
    assert evidence_json["membership"] == [101]
    assert evidence_json["history"][1]["watchedAt"] is None
    assert evidence_json["nextUp"] == []
    assert stat.S_IMODE(evidence.stat().st_mode) == OBSERVED_PRIVATE_MODE
    for secret in ("PRIVATE_", "scrob.invalid", "API TITLE", "HISTORY TITLE"):
        assert secret not in evidence_text


def test_apply_rerun_is_idempotent_and_does_not_create_duplicate_list_or_state(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = tmp_path / "evidence.json"
    apply_module.apply_migration(archive, env_file, evidence, transport=transport, sleep_fn=lambda _: None)
    first_state = (set(transport.membership), dict(transport.history))

    apply_module.apply_migration(archive, env_file, evidence, transport=transport, sleep_fn=lambda _: None)

    assert (transport.membership, transport.history) == first_state
    assert transport.list_creates == 0
    assert transport.item_posts == 1
    assert transport.import_posts == 2


def test_apply_creates_one_private_target_when_absent(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    transport.lists = []

    apply_module.apply_migration(
        archive,
        env_file,
        tmp_path / "evidence.json",
        transport=transport,
        sleep_fn=lambda _: None,
    )

    assert transport.list_creates == 1
    assert len(transport.lists) == 1


@pytest.mark.parametrize("condition,code", [("duplicate", "target_list_ambiguous"), ("public", "target_list_invalid")])
def test_apply_fails_closed_on_list_ambiguity_or_privacy(tmp_path: Path, condition: str, code: str) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    if condition == "duplicate":
        transport.lists.append(transport._list_summary(42))
    else:
        transport.lists = [transport._list_summary(41, privacy="public")]

    with pytest.raises(apply_module.MigrationError, match=f"^{code}$"):
        apply_module.apply_migration(
            archive,
            env_file,
            tmp_path / "evidence.json",
            transport=transport,
            sleep_fn=lambda _: None,
        )


def test_apply_preflight_rejects_additional_duplicate_or_timestamp_conflict(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    transport.history[(999, 1, 1)] = None
    with pytest.raises(apply_module.MigrationError, match="^history_preflight_mismatch$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)

    transport.history = {(101, 1, 1): "2026-01-03T00:00:00Z"}
    with pytest.raises(apply_module.MigrationError, match="^history_preflight_mismatch$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)


@pytest.mark.parametrize(
    "mode,code",
    [
        ("redirect", "http_redirect_rejected"),
        ("timeout", "http_timeout"),
        ("oversize", "http_response_oversize"),
        ("malformed", "http_response_malformed"),
    ],
)
def test_apply_redacts_http_boundary_failures(tmp_path: Path, mode: str, code: str) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    transport.mode = mode
    with pytest.raises(apply_module.MigrationError, match=f"^{code}$") as error:
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)
    assert "PRIVATE" not in str(error.value)
    assert "invalid" not in str(error.value)


def test_apply_rejects_failed_or_unknown_import_status(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    transport.mode = "import_failed"
    with pytest.raises(apply_module.MigrationError, match="^import_failed$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)


def test_apply_requires_exact_integer_zero_import_error_counts(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    transport.mode = "boolean_import_errors"

    with pytest.raises(apply_module.MigrationError, match="^import_failed$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)


def test_apply_requires_strict_private_single_link_env_file(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    env_file.chmod(0o400 if os.name == "nt" else 0o644)
    with pytest.raises(apply_module.MigrationError, match="^environment_file_unprotected$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport)

    protect(env_file)
    os.link(env_file, tmp_path / "env-peer")
    with pytest.raises(apply_module.MigrationError, match="^environment_file_unsafe$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport)


def test_apply_rejects_extra_env_keys_and_public_http(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    env_file.write_text(env_file.read_text(encoding="utf-8") + "PRIVATE_EXTRA=secret\n", encoding="utf-8")
    protect(env_file)
    with pytest.raises(apply_module.MigrationError, match="^environment_key_rejected$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport)

    env_file.write_text(env_file.read_text(encoding="utf-8").split("PRIVATE_EXTRA")[0].replace("https://", "http://").replace("false", "true"), encoding="utf-8")
    protect(env_file)
    with pytest.raises(apply_module.MigrationError, match="^http_endpoint_rejected$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport)


def test_apply_private_http_requires_a_literal_private_ip(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    env_file.write_text(
        env_file.read_text(encoding="utf-8")
        .replace("https://scrob.invalid", "http://localhost:8080")
        .replace("SCROB_ALLOW_PRIVATE_HTTP=false", "SCROB_ALLOW_PRIVATE_HTTP=true"),
        encoding="utf-8",
    )
    protect(env_file)

    with pytest.raises(apply_module.MigrationError, match="^http_endpoint_rejected$"):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport)


@pytest.mark.parametrize(
    "host",
    ["169.254.169.254", "0.0.0.0", "224.0.0.1", "[fe80::1]", "[::]"],
)
def test_apply_private_http_rejects_non_lan_special_addresses(host: str) -> None:
    apply_module = load_script("apply-scrob-migration.py")

    with pytest.raises(apply_module.MigrationError, match="^http_endpoint_rejected$"):
        apply_module._validate_base_url(f"http://{host}:8080", True)


@pytest.mark.parametrize("host", ["127.0.0.1", "10.0.0.1", "172.16.0.1", "192.168.50.163", "[fc00::1]"])
def test_apply_private_http_allows_only_literal_loopback_rfc1918_or_ula(host: str) -> None:
    apply_module = load_script("apply-scrob-migration.py")

    assert apply_module._validate_base_url(f"http://{host}:8080", True) == f"http://{host}:8080"


@pytest.mark.parametrize(
    "script_name",
    ["capture-retained-tv-v2.py", "build-scrob-migration.py", "apply-scrob-migration.py", "reconcile-scrob-migration.py"],
)
def test_private_file_read_revalidates_post_open_metadata(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    script_name: str,
) -> None:
    module = load_script(script_name)
    target = tmp_path / "input.bin"
    target.write_bytes(b"safe")
    protect(target)
    original_fstat = module.os.fstat

    class ChangedLinkStat:
        def __init__(self, observed: os.stat_result):
            self.st_dev = observed.st_dev
            self.st_ino = observed.st_ino
            self.st_mode = observed.st_mode
            self.st_nlink = 2
            self.st_uid = getattr(observed, "st_uid", 0)
            self.st_size = observed.st_size

    monkeypatch.setattr(module.os, "fstat", lambda descriptor: ChangedLinkStat(original_fstat(descriptor)))

    with pytest.raises(module.MigrationError, match="^probe_file_unsafe$"):
        module._read_private_file(target, prefix="probe", maximum_bytes=1024)


@pytest.mark.parametrize(
    "script_name",
    ["capture-retained-tv-v2.py", "build-scrob-migration.py", "apply-scrob-migration.py", "reconcile-scrob-migration.py"],
)
def test_private_directory_mode_requires_exact_0700(script_name: str) -> None:
    module = load_script(script_name)

    assert module._is_private_directory_mode(0o700)
    assert not module._is_private_directory_mode(0o755)


@pytest.mark.parametrize(
    "script_name",
    ["capture-retained-tv-v2.py", "build-scrob-migration.py", "apply-scrob-migration.py", "reconcile-scrob-migration.py"],
)
def test_atomic_publish_fsyncs_parent_directory(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    script_name: str,
) -> None:
    module = load_script(script_name)
    calls: list[tuple[str, object]] = []
    monkeypatch.setattr(module.os, "name", "posix")
    monkeypatch.setattr(module.os, "open", lambda path, flags: calls.append(("open", path)) or 91)
    monkeypatch.setattr(module.os, "fsync", lambda descriptor: calls.append(("fsync", descriptor)))
    monkeypatch.setattr(module.os, "close", lambda descriptor: calls.append(("close", descriptor)))

    module._fsync_parent_directory(tmp_path / "result.json")

    assert calls == [("open", tmp_path), ("fsync", 91), ("close", 91)]


@pytest.mark.parametrize(
    "script_name",
    ["capture-retained-tv-v2.py", "apply-scrob-migration.py", "reconcile-scrob-migration.py"],
)
def test_migration_output_rejects_foreign_owned_existing_target(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    script_name: str,
) -> None:
    module = load_script(script_name)
    target = tmp_path / "existing.json"
    target.write_text("preserve", encoding="utf-8")
    original_lstat = Path.lstat

    class ForeignOwnedStat:
        def __init__(self, observed: os.stat_result):
            self.st_mode = observed.st_mode
            self.st_nlink = observed.st_nlink
            self.st_uid = 424242

    def foreign_target_lstat(path: Path):
        observed = original_lstat(path)
        return ForeignOwnedStat(observed) if path == target else observed

    parent_uid = original_lstat(target.parent).st_uid
    monkeypatch.setattr(module.os, "geteuid", lambda: parent_uid, raising=False)
    monkeypatch.setattr(Path, "lstat", foreign_target_lstat)

    with pytest.raises(module.MigrationError, match="^output_target_unsafe$"):
        module._assert_safe_output(target)

    assert target.read_text(encoding="utf-8") == "preserve"


def test_apply_overwrites_token_buffer_even_when_request_fails(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    seen: list[object] = []
    original = apply_module.TokenSecret

    class ObservedToken(original):
        def __init__(self, value: str):
            super().__init__(value)
            seen.append(self)

    monkeypatch.setattr(apply_module, "TokenSecret", ObservedToken)
    transport.mode = "import_failed"
    with pytest.raises(apply_module.MigrationError):
        apply_module.apply_migration(archive, env_file, tmp_path / "e.json", transport=transport, sleep_fn=lambda _: None)
    assert len(seen) == 1
    assert seen[0].is_cleared


def test_apply_stdout_stderr_evidence_and_exception_do_not_leak_secrets(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = tmp_path / "evidence.json"
    apply_module.apply_migration(archive, env_file, evidence, transport=transport, sleep_fn=lambda _: None)
    captured = capsys.readouterr()
    material = captured.out + captured.err + evidence.read_text(encoding="utf-8")
    for secret in ("PRIVATE_PASSWORD", "PRIVATE_API_KEY", "PRIVATE_BEARER", "PRIVATE API TITLE", "scrob.invalid"):
        assert secret not in material


def test_apply_history_requires_watched_at_key_but_accepts_explicit_null(tmp_path: Path) -> None:
    apply_module, _, _, transport = apply_fixture(tmp_path)
    transport.history = {(101, 1, 2): None}

    assert apply_module._read_history(transport, "PRIVATE_API_KEY") == {(101, 1, 2): None}

    transport.mode = "history_missing_watched_at"
    with pytest.raises(apply_module.MigrationError, match="^history_response_invalid$"):
        apply_module._read_history(transport, "PRIVATE_API_KEY")


@pytest.mark.parametrize("mode", ["next_up_duplicate_show", "next_up_duplicate_episode"])
def test_apply_next_up_rejects_duplicate_show_or_episode_identity(tmp_path: Path, mode: str) -> None:
    apply_module, _, _, transport = apply_fixture(tmp_path)
    transport.mode = mode

    with pytest.raises(apply_module.MigrationError, match="^next_up_response_invalid$"):
        apply_module._read_next_up(transport, "PRIVATE_API_KEY")


@pytest.mark.parametrize("collision", ["archive", "environment"])
def test_apply_rejects_evidence_collision_with_protected_inputs(tmp_path: Path, collision: str) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = archive if collision == "archive" else env_file

    with pytest.raises(apply_module.MigrationError, match="^output_target_unsafe$"):
        apply_module.apply_migration(archive, env_file, evidence, transport=transport, sleep_fn=lambda _: None)

    assert transport.requests == []


def test_apply_rejects_unsafe_evidence_target_before_http(tmp_path: Path) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = tmp_path / "evidence.json"
    evidence.write_text("preserve", encoding="utf-8")
    os.link(evidence, tmp_path / "evidence-peer.json")

    with pytest.raises(apply_module.MigrationError, match="^output_target_unsafe$"):
        apply_module.apply_migration(archive, env_file, evidence, transport=transport, sleep_fn=lambda _: None)

    assert transport.requests == []
    assert evidence.read_text(encoding="utf-8") == "preserve"


@pytest.mark.skipif(os.name == "nt", reason="POSIX output mode contract")
@pytest.mark.parametrize("mode", [0o640, 0o644])
def test_apply_rejects_preexisting_nonprivate_evidence_before_http(tmp_path: Path, mode: int) -> None:
    apply_module, archive, env_file, transport = apply_fixture(tmp_path)
    evidence = tmp_path / "evidence.json"
    evidence.write_text("preserve", encoding="utf-8")
    evidence.chmod(mode)

    with pytest.raises(apply_module.MigrationError, match="^output_target_unsafe$"):
        apply_module.apply_migration(archive, env_file, evidence, transport=transport)

    assert transport.requests == []
    assert evidence.read_text(encoding="utf-8") == "preserve"


def write_hmac_env(path: Path, value: str = "0123456789abcdef0123456789abcdef") -> Path:
    path.write_text(f"SCROB_MIGRATION_HMAC_KEY={value}\n", encoding="utf-8")
    return protect(path)


def evidence_from_archive(archive: Path, output: Path) -> Path:
    _, values = read_zip(archive)
    membership = [row["show"]["ids"]["tmdb"] for row in values["lists-watchlist.json"]]
    history = []
    for name, rows in values.items():
        if not name.startswith("watched-history-"):
            continue
        history.extend(
            {
                "tmdbId": row["show"]["ids"]["tmdb"],
                "seasonNumber": row["episode"]["season"],
                "episodeNumber": row["episode"]["number"],
                "watchedAt": row["watched_at"],
            }
            for row in rows
        )
    return write_json(
        output,
        {
            "contractVersion": "scrob-migration-evidence-v1",
            "listId": 41,
            "membership": membership,
            "history": history,
            "nextUp": [],
            "counts": {"membership": len(membership), "history": len(history), "nextUp": 0},
        },
    )


def test_reconcile_emits_only_hmac_digests_and_counts(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")
    report_path = tmp_path / "reconcile.json"

    report = reconcile.reconcile_migration(archive, evidence, key_env, report_path)

    assert report["status"] == "matched"
    assert report["counts"] == {
        "membershipExpected": 1,
        "membershipActual": 1,
        "historyExpected": 2,
        "historyActual": 2,
        "missing": 0,
        "additional": 0,
        "duplicate": 0,
        "conflict": 0,
    }
    text = report_path.read_text(encoding="utf-8")
    assert "101" not in text
    assert "PRIVATE" not in text
    assert stat.S_IMODE(report_path.stat().st_mode) == OBSERVED_PRIVATE_MODE
    assert all(len(value) == 64 for value in report["digests"].values())
    assert report["digests"]["membershipExpected"] == report["digests"]["membershipActual"]
    assert report["digests"]["historyExpected"] == report["digests"]["historyActual"]


@pytest.mark.parametrize("suffix", ["01", "0", "1" * 10000], ids=["leading-zero", "zero", "huge"])
def test_reconcile_rejects_noncanonical_or_unbounded_history_member_before_hmac(tmp_path: Path, suffix: str) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    rename_zip_member(archive, "watched-history-1.json", f"watched-history-{suffix}.json")
    baseline = tmp_path / "baseline"
    baseline.mkdir(mode=0o700)
    evidence = evidence_from_archive(build_archive(baseline)[1], tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.MigrationError, match="^archive_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")


def test_reconcile_rejects_nonfinite_archive_and_evidence_json(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")
    replace_zip_member(archive, "lists-watchlist.json", b"[Infinity]")
    with pytest.raises(reconcile.MigrationError, match="^archive_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    fresh = tmp_path / "fresh-reconcile"
    fresh.mkdir(mode=0o700)
    _, archive, _ = build_archive(fresh)
    evidence = tmp_path / "nonfinite-evidence.json"
    evidence.write_text(
        '{"contractVersion":"scrob-migration-evidence-v1","listId":NaN,'
        '"membership":[],"history":[],"nextUp":[],"counts":{"membership":0,"history":0,"nextUp":0}}',
        encoding="utf-8",
    )
    protect(evidence)
    with pytest.raises(reconcile.MigrationError, match="^evidence_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")


@pytest.mark.parametrize(
    "mutation,reason",
    [
        (lambda data: data["membership"].clear(), "membership_missing"),
        (lambda data: data["membership"].append(999), "membership_additional"),
        (lambda data: data["history"].append(dict(data["history"][0])), "history_duplicate"),
        (lambda data: data["history"][0].update({"watchedAt": "2026-09-01T00:00:00Z"}), "history_conflict"),
    ],
)
def test_reconcile_detects_missing_additional_duplicate_and_conflict(tmp_path: Path, mutation, reason: str) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    data = json.loads(evidence.read_text(encoding="utf-8"))
    mutation(data)
    write_json(evidence, data)
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.ReconciliationMismatch, match="^reconciliation_mismatch$") as error:
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    report = error.value.report
    assert reason in report["reasons"]
    assert "101" not in json.dumps(report)


def test_reconcile_duplicate_history_with_different_timestamp_is_duplicate_and_conflict(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    data = json.loads(evidence.read_text(encoding="utf-8"))
    duplicate = dict(data["history"][0])
    duplicate["watchedAt"] = "2026-09-01T00:00:00Z"
    data["history"].append(duplicate)
    data["counts"]["history"] += 1
    write_json(evidence, data)
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.ReconciliationMismatch) as error:
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    report = error.value.report
    assert report["counts"]["duplicate"] == 1
    assert report["counts"]["conflict"] == 1
    assert {"history_duplicate", "history_conflict"}.issubset(report["reasons"])
    assert report["digests"]["historyExpected"] != report["digests"]["historyActual"]


def test_reconcile_history_requires_watched_at_key_but_accepts_explicit_null(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")

    reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "matched.json")

    data = json.loads(evidence.read_text(encoding="utf-8"))
    data["history"][1].pop("watchedAt")
    write_json(evidence, data)
    with pytest.raises(reconcile.MigrationError, match="^evidence_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "invalid.json")


@pytest.mark.parametrize("duplicate_kind", ["show", "episode"])
def test_reconcile_next_up_rejects_duplicate_show_or_episode_identity(tmp_path: Path, duplicate_kind: str) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    data = json.loads(evidence.read_text(encoding="utf-8"))
    data["nextUp"] = [
        {"tmdbId": 101, "tmdbEpisodeId": 1001, "seasonNumber": 1, "episodeNumber": 1},
        {
            "tmdbId": 101 if duplicate_kind == "show" else 102,
            "tmdbEpisodeId": 1002 if duplicate_kind == "show" else 1001,
            "seasonNumber": 1,
            "episodeNumber": 2,
        },
    ]
    data["counts"]["nextUp"] = 2
    write_json(evidence, data)
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.MigrationError, match="^evidence_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")


def test_reconcile_hmac_key_changes_digest_without_exposing_key(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    first_key = write_hmac_env(tmp_path / "first.env")
    second_key = write_hmac_env(tmp_path / "second.env", "abcdef0123456789abcdef0123456789")

    first = reconcile.reconcile_migration(archive, evidence, first_key, tmp_path / "first.json")
    second = reconcile.reconcile_migration(archive, evidence, second_key, tmp_path / "second.json")

    assert first["digests"] != second["digests"]
    assert "0123456789abcdef" not in json.dumps(first)
    assert "abcdef0123456789" not in json.dumps(second)


def test_reconcile_uses_constant_time_hmac_equality(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")
    observed: list[tuple[str, str]] = []
    original = reconcile.hmac.compare_digest

    def observe(left: str, right: str) -> bool:
        observed.append((left, right))
        return original(left, right)

    monkeypatch.setattr(reconcile.hmac, "compare_digest", observe)

    reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    assert len(observed) == 2
    assert all(len(left) == len(right) == 64 for left, right in observed)


def test_reconcile_rejects_unprotected_or_extra_key_env_without_leaking(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = tmp_path / "hmac.env"
    key_env.write_text("SCROB_MIGRATION_HMAC_KEY=PRIVATE_HMAC_SECRET\nEXTRA=no\n", encoding="utf-8")
    protect(key_env)

    with pytest.raises(reconcile.MigrationError, match="^environment_key_rejected$") as error:
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")
    assert "PRIVATE_HMAC_SECRET" not in str(error.value)


def test_reconcile_requires_protected_single_link_archive_evidence_and_key(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")

    evidence.chmod(0o400 if os.name == "nt" else 0o644)
    with pytest.raises(reconcile.MigrationError, match="^evidence_file_unprotected$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    protect(evidence)
    os.link(archive, tmp_path / "archive-peer.zip")
    with pytest.raises(reconcile.MigrationError, match="^archive_file_unsafe$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")


def test_reconcile_rejects_duplicate_json_keys_and_noncanonical_evidence(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = tmp_path / "evidence.json"
    evidence.write_text(
        '{"contractVersion":"scrob-migration-evidence-v1",'
        '"listId":41,"membership":[101],"membership":[101],'
        '"history":[],"nextUp":[],"counts":{"membership":1,"history":0,"nextUp":0}}',
        encoding="utf-8",
    )
    protect(evidence)
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.MigrationError, match="^evidence_invalid$"):
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")


def test_reconcile_rejects_unsafe_report_target_without_replacing_it(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")
    target = tmp_path / "report.json"
    target.write_text("preserve", encoding="utf-8")
    os.link(target, tmp_path / "report-peer.json")

    with pytest.raises(reconcile.MigrationError, match="^output_target_unsafe$"):
        reconcile.reconcile_migration(archive, evidence, key_env, target)

    assert target.read_text(encoding="utf-8") == "preserve"


@pytest.mark.skipif(os.name == "nt", reason="POSIX output mode contract")
@pytest.mark.parametrize("mode", [0o640, 0o644])
def test_reconcile_rejects_preexisting_nonprivate_report(tmp_path: Path, mode: int) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    key_env = write_hmac_env(tmp_path / "hmac.env")
    report = tmp_path / "report.json"
    report.write_text("preserve", encoding="utf-8")
    report.chmod(mode)

    with pytest.raises(reconcile.MigrationError, match="^output_target_unsafe$"):
        reconcile.reconcile_migration(archive, evidence, key_env, report)

    assert report.read_text(encoding="utf-8") == "preserve"


def test_reconcile_writes_redacted_mismatch_report_before_raising(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    value = json.loads(evidence.read_text(encoding="utf-8"))
    value["membership"] = []
    value["counts"]["membership"] = 0
    write_json(evidence, value)
    key_env = write_hmac_env(tmp_path / "hmac.env")
    report_path = tmp_path / "report.json"

    with pytest.raises(reconcile.ReconciliationMismatch, match="^reconciliation_mismatch$"):
        reconcile.reconcile_migration(archive, evidence, key_env, report_path)

    report_text = report_path.read_text(encoding="utf-8")
    assert json.loads(report_text)["status"] == "mismatch"
    assert "101" not in report_text
    assert stat.S_IMODE(report_path.stat().st_mode) == OBSERVED_PRIVATE_MODE


def test_reconcile_rejects_inconsistent_next_up_evidence_count(tmp_path: Path) -> None:
    reconcile = load_script("reconcile-scrob-migration.py")
    _, archive, _ = build_archive(tmp_path)
    evidence = evidence_from_archive(archive, tmp_path / "evidence.json")
    value = json.loads(evidence.read_text(encoding="utf-8"))
    value["counts"]["nextUp"] = 1
    write_json(evidence, value)
    key_env = write_hmac_env(tmp_path / "hmac.env")

    with pytest.raises(reconcile.ReconciliationMismatch, match="^reconciliation_mismatch$") as error:
        reconcile.reconcile_migration(archive, evidence, key_env, tmp_path / "report.json")

    assert "evidence_count_mismatch" in error.value.report["reasons"]
