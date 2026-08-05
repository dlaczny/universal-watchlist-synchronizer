from __future__ import annotations

import os
from pathlib import Path
import re
import shutil
import stat
import subprocess

import pytest
import yaml


ROOT = Path(__file__).resolve().parents[2]
SCROB_COMPOSE = ROOT / "deploy" / "scrob" / "compose.yaml"
SCROB_ENV_EXAMPLE = ROOT / "deploy" / "scrob" / "scrob.env.example"
PRODUCTION_COMPOSE = ROOT / "deploy" / "production" / "compose.yaml"
RESOLVER = ROOT / "scripts" / "resolve-scrob-image.sh"
DEPLOY = ROOT / "scripts" / "deploy-scrob.sh"
BACKUP = ROOT / "scripts" / "backup-scrob.sh"
RESTORE = ROOT / "scripts" / "restore-scrob-backup.sh"
RUNBOOK = ROOT / "docs" / "runbooks" / "tv_sync_operations.md"
GITIGNORE = ROOT / ".gitignore"

SCROB_TAG = "1.52.1-omnibus"
SCROB_DIGEST = "sha256:9c62a92d2952ff53445f9b95c785d9ecb9dd628698f4398667359129d9eeb0dd"
SCROB_IMAGE = f"ghcr.io/ellite/scrob:{SCROB_TAG}@{SCROB_DIGEST}"
APP_VOLUME = "scrob_app_data"
POSTGRES_VOLUME = "scrob_postgres_data"
FORBIDDEN_DESTINATION_CONFIG = re.compile(
    r"(?:sonarr|radarr|push_(?:collection|watched|playback|ratings|watchlist))",
    re.IGNORECASE,
)


def read_compose(path: Path) -> dict[str, object]:
    value = yaml.safe_load(path.read_text(encoding="utf-8"))
    assert isinstance(value, dict)
    return value


def assert_immutable_scrob_image(image: object) -> None:
    assert isinstance(image, str)
    assert image == SCROB_IMAGE
    assert ":latest" not in image
    assert re.fullmatch(
        rf"ghcr\.io/ellite/scrob:{re.escape(SCROB_TAG)}@sha256:[0-9a-f]{{64}}",
        image,
    )


def assert_secret_mode_is_0600(path: Path) -> None:
    assert stat.S_IMODE(path.stat().st_mode) == 0o600


def git_bash() -> str:
    found = shutil.which("bash")
    if found and not (os.name == "nt" and found.lower().endswith("system32\\bash.exe")):
        return found
    candidate = Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "Git/bin/bash.exe"
    if candidate.exists():
        return str(candidate)
    raise AssertionError("Git Bash is required for the resolver contract test")


def bash_path(path: Path) -> str:
    resolved = path.resolve()
    if os.name != "nt":
        return str(resolved)
    drive = resolved.drive.rstrip(":").lower()
    return f"/{drive}/" + "/".join(resolved.parts[1:])


def test_scrob_compose_is_pinned_private_and_persistent() -> None:
    compose = read_compose(SCROB_COMPOSE)
    assert compose["name"] == "watchlist-scrob"
    assert set(compose["services"]) == {"scrob"}
    service = compose["services"]["scrob"]

    assert_immutable_scrob_image(service["image"])
    assert service["ports"] == ["192.168.50.163:7330:7330"]
    assert service["environment"].items() >= {
        "ENABLE_REGISTRATIONS": "false",
        "TZ": "Europe/Warsaw",
    }.items()
    assert service["volumes"] == [
        f"{APP_VOLUME}:/app/backend/data",
        f"{POSTGRES_VOLUME}:/app/postgres/data",
    ]
    assert compose["volumes"] == {APP_VOLUME: None, POSTGRES_VOLUME: None}
    assert service["restart"] == "unless-stopped"
    assert service["healthcheck"]["test"] != ["NONE"]
    assert "127.0.0.1:7331/health" in " ".join(service["healthcheck"]["test"])
    assert "127.0.0.1:7330" in " ".join(service["healthcheck"]["test"])
    assert service["healthcheck"].items() >= {
        "interval": "15s",
        "timeout": "5s",
        "retries": 12,
        "start_period": "60s",
    }.items()
    assert service["logging"] == {
        "driver": "json-file",
        "options": {"max-size": "10m", "max-file": "3"},
    }
    assert service["cpus"] == "1.0"
    assert service["mem_limit"] == "1200m"

    public_package = (
        SCROB_COMPOSE.read_text(encoding="utf-8")
        + SCROB_ENV_EXAMPLE.read_text(encoding="utf-8")
    )
    assert FORBIDDEN_DESTINATION_CONFIG.search(public_package) is None
    assert "0.0.0.0:7330" not in public_package


@pytest.mark.parametrize(
    "image",
    [
        "ghcr.io/ellite/scrob:latest",
        "ghcr.io/ellite/scrob:latest-omnibus",
        f"ghcr.io/ellite/scrob:{SCROB_TAG}",
        f"ghcr.io/ellite/scrob:{SCROB_TAG}@sha256:{'0' * 64}",
    ],
)
def test_image_policy_rejects_latest_missing_or_wrong_digest(image: str) -> None:
    with pytest.raises(AssertionError):
        assert_immutable_scrob_image(image)


def test_scrob_is_not_coupled_to_the_api_worker_release() -> None:
    production = PRODUCTION_COMPOSE.read_text(encoding="utf-8").lower()
    assert "scrob" not in production
    assert "/app/backend/data" not in production
    assert "/app/postgres/data" not in production
    assert APP_VOLUME not in production
    assert POSTGRES_VOLUME not in production


def test_secret_boundary_ignores_host_env_and_rejects_world_readable_mode(
    tmp_path: Path,
) -> None:
    assert "deploy/scrob/scrob.env" in GITIGNORE.read_text(encoding="utf-8").splitlines()
    assert not (ROOT / "deploy" / "scrob" / "scrob.env").exists()

    world_readable = tmp_path / "scrob.env"
    world_readable.write_text("SECRET_KEY=\n", encoding="utf-8")
    world_readable.chmod(0o644)
    with pytest.raises(AssertionError):
        assert_secret_mode_is_0600(world_readable)

    if os.name != "nt":
        world_readable.chmod(0o600)
        assert_secret_mode_is_0600(world_readable)

    deploy_text = DEPLOY.read_text(encoding="utf-8")
    restore_text = RESTORE.read_text(encoding="utf-8")
    for text in (deploy_text, restore_text):
        assert "stat -c '%a'" in text
        assert "600" in text
        assert "set -x" not in text
        assert "printenv" not in text
        assert "env |" not in text


def test_resolver_outputs_only_the_approved_multi_architecture_reference(
    tmp_path: Path,
) -> None:
    fake_bin = tmp_path / "bin"
    fake_bin.mkdir()
    command_log = tmp_path / "docker.log"
    fake_docker = fake_bin / "docker"
    fake_docker.write_text(
        "#!/usr/bin/env bash\n"
        "printf '%s\\n' \"$*\" >\"$SCROB_TEST_DOCKER_LOG\"\n"
        "cat <<'JSON'\n"
        "{"
        f'"digest":"{SCROB_DIGEST}",'
        '"mediaType":"application/vnd.oci.image.index.v1+json",'
        '"manifests":['
        '{"digest":"sha256:1111111111111111111111111111111111111111111111111111111111111111",'
        '"platform":{"architecture":"amd64","os":"linux"}},'
        '{"digest":"sha256:2222222222222222222222222222222222222222222222222222222222222222",'
        '"platform":{"architecture":"arm64","os":"linux"}}]}\n'
        "JSON\n",
        encoding="utf-8",
        newline="\n",
    )
    fake_docker.chmod(0o755)

    environment = os.environ.copy()
    environment["PATH"] = f"{fake_bin}{os.pathsep}{environment['PATH']}"
    environment["SCROB_TEST_DOCKER_LOG"] = str(command_log)
    bash = git_bash()

    resolved = subprocess.run(
        [bash, bash_path(RESOLVER), SCROB_TAG],
        cwd=ROOT,
        env=environment,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    assert resolved.returncode == 0, resolved.stderr
    assert resolved.stdout == f"{SCROB_IMAGE}\n"
    assert resolved.stderr == ""
    assert command_log.read_text(encoding="utf-8").strip() == (
        "buildx imagetools inspect "
        f"ghcr.io/ellite/scrob:{SCROB_TAG} --format {{{{json .Manifest}}}}"
    )

    rejected = subprocess.run(
        [bash, bash_path(RESOLVER), "latest-omnibus"],
        cwd=ROOT,
        env=environment,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    assert rejected.returncode != 0
    assert rejected.stdout == ""


def test_dark_deploy_gates_resources_and_preserves_api_worker_release() -> None:
    text = DEPLOY.read_text(encoding="utf-8")
    assert 'SCROB_ENV_FILE="/opt/watchlist-prod/scrob/scrob.env"' in text
    assert 'COMPOSE_FILE="/opt/watchlist-prod/repository/deploy/scrob/compose.yaml"' in text
    assert 'BACKEND_HEALTH_URL="http://127.0.0.1:5000/healthz"' in text
    assert 'MIN_AVAILABLE_MEMORY_MIB="1024"' in text
    assert 'MAX_MEMORY_PRESSURE_AVG10="1.00"' in text
    assert 'MIN_FREE_DISK_MIB="4096"' in text
    assert 'LOCK_FILE="/opt/watchlist-prod/scrob.lock"' in text
    assert "flock -n 9" in text
    assert "validate_scrob_env" in text
    assert "config --quiet" in text
    assert "nproc" in text
    assert "/proc/meminfo" in text
    assert "/proc/pressure/memory" in text
    assert "df -Pm" in text
    assert "MIN_AVAILABLE_MEMORY_MIB" in text
    assert "MAX_MEMORY_PRESSURE_AVG10" in text
    assert "MIN_FREE_DISK_MIB" in text
    assert "sha256sum" in text
    assert "BACKEND_HEALTH_URL" in text
    assert "up -d --no-deps scrob" in text
    assert "stop scrob" in text
    assert 'readonly SCROB_CONTAINER="watchlist-scrob"' in text
    assert 'docker stop "$SCROB_CONTAINER"' in text
    assert "com.docker.compose.project" in text
    assert "com.docker.compose.service" in text
    assert SCROB_IMAGE in text
    handle_exit = text[text.index("handle_exit()"):text.index("trap handle_exit")]
    assert handle_exit.index("leave_dark") < handle_exit.index("rm -rf")
    assert "deploy/production/compose.yaml" not in text
    assert "movie-sync-worker" not in text
    assert "WATCHLIST_CONFIG_DIR" not in text


def test_backup_quiesces_writers_and_emits_restricted_consistent_artifacts() -> None:
    text = BACKUP.read_text(encoding="utf-8")
    assert SCROB_IMAGE in text
    assert 'readonly SCROB_CONTAINER="watchlist-scrob"' in text
    assert 'LOCK_FILE="/opt/watchlist-prod/scrob.lock"' in text
    assert "flock -n 9" in text
    assert "validate_scrob_env" in text
    assert "--format '{{.Config.Image}}'" in text
    assert "trap " in text
    assert "supervisorctl stop backend frontend" in text
    assert "supervisorctl start backend frontend" in text
    assert "pg_dump" in text
    assert "--format=custom" in text
    assert "/app/backend/data" in text
    assert "tar " in text
    assert "sha256sum" in text
    assert "stat -c '%s'" in text
    assert "tableCount" in text
    assert "rowCount" in text
    assert "set -x" not in text
    assert "printenv" not in text
    assert "docker logs" not in text


def test_restore_is_isolated_loopback_only_and_cleans_only_labeled_resources() -> None:
    text = RESTORE.read_text(encoding="utf-8")
    assert "manifest_value image" in text
    assert "watchlist-scrob-restore-" in text
    assert "127.0.0.1::7330" in text
    assert "docker network create" in text
    assert "--internal" in text
    assert "docker network inspect" in text
    assert "docker network rm" in text
    assert 'LOCK_FILE="/opt/watchlist-prod/scrob.lock"' in text
    assert "flock -n 9" in text
    assert "validate_scrob_env" in text
    assert "io.watchlist.scrob.restore" in text
    assert "docker volume inspect" in text
    assert "docker inspect" in text
    assert "pg_restore" in text
    assert "--exit-on-error" in text
    assert "tableCount" in text
    assert "rowCount" in text
    assert "127.0.0.1:7331/health" in text
    assert "127.0.0.1:7330" in text
    assert "validate_resource_names" in text
    assert "docker volume rm" in text
    assert APP_VOLUME not in text
    assert POSTGRES_VOLUME not in text
    assert "0.0.0.0" not in text
    assert "set -x" not in text
    assert "printenv" not in text


def test_runbook_records_scrob_dark_deploy_backup_and_restore_gates() -> None:
    text = RUNBOOK.read_text(encoding="utf-8")
    for required in (
        "scripts/deploy-scrob.sh",
        "scripts/backup-scrob.sh",
        "scripts/restore-scrob-backup.sh",
        "1.52.1-omnibus",
        SCROB_DIGEST,
        "1024 MiB",
        "4096 MiB",
        "memory pressure",
        "127.0.0.1",
        "0600",
    ):
        assert required in text
