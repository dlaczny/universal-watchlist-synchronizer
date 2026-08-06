from __future__ import annotations

import hashlib
import io
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tarfile
import textwrap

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


def write_executable(path: Path, content: str) -> None:
    path.write_text(textwrap.dedent(content).lstrip(), encoding="utf-8", newline="\n")
    path.chmod(0o755)


def materialize_scrob_script(source: Path, tmp_path: Path) -> tuple[Path, Path]:
    deploy_root = tmp_path / "watchlist-prod"
    compose_path = deploy_root / "repository/deploy/scrob/compose.yaml"
    env_path = deploy_root / "scrob/scrob.env"
    compose_path.parent.mkdir(parents=True)
    env_path.parent.mkdir(parents=True)
    shutil.copy2(SCROB_COMPOSE, compose_path)
    env_path.write_text(
        f"SECRET_KEY={'a' * 64}\nPUID=1000\nPGID=1000\n",
        encoding="utf-8",
        newline="\n",
    )
    meminfo = tmp_path / "meminfo"
    pressure = tmp_path / "memory-pressure"
    meminfo.write_text(
        "MemTotal:        4194304 kB\nMemAvailable:    2097152 kB\n",
        encoding="utf-8",
        newline="\n",
    )
    pressure.write_text(
        "some avg10=0.00 avg60=0.00 avg300=0.00 total=0\n",
        encoding="utf-8",
        newline="\n",
    )

    replacements = {
        "/opt/watchlist-prod/repository/deploy/scrob/compose.yaml": bash_path(compose_path),
        "/opt/watchlist-prod/scrob/scrob.env": bash_path(env_path),
        "/opt/watchlist-prod/backups/scrob": bash_path(deploy_root / "backups/scrob"),
        "/opt/watchlist-prod/scrob.lock": bash_path(deploy_root / "scrob.lock"),
        "/opt/watchlist-prod": bash_path(deploy_root),
        "/proc/meminfo": bash_path(meminfo),
        "/proc/pressure/memory": bash_path(pressure),
    }
    content = source.read_text(encoding="utf-8")
    for original, replacement in replacements.items():
        content = content.replace(original, replacement)
    content = content.replace(
        'readonly HEALTH_ATTEMPTS="60"',
        'readonly HEALTH_ATTEMPTS="2"',
    )
    script = tmp_path / source.name
    write_executable(script, content)
    return script, deploy_root


def fake_shell_environment(
    tmp_path: Path,
    *,
    env_mode: str = "600",
) -> tuple[dict[str, str], Path, Path]:
    fake_bin = tmp_path / "fake-bin"
    fake_bin.mkdir()
    command_log = tmp_path / "commands.log"
    docker_state = tmp_path / "docker-state"
    environment = os.environ.copy()
    environment.update(
        {
            "PATH": f"{fake_bin}{os.pathsep}{environment['PATH']}",
            "FAKE_BIN": str(fake_bin),
            "FAKE_COMMAND_LOG": str(command_log),
            "FAKE_DOCKER_STATE": str(docker_state),
            "FAKE_ENV_MODE": env_mode,
        }
    )
    boundary = tmp_path / "fake-boundaries.sh"
    boundary.write_text(
        "for fake_command in docker stat flock sleep nproc df curl; do\n"
        "  eval \"$fake_command() { \\\"\\$FAKE_BIN/$fake_command\\\" \\\"\\$@\\\"; }\"\n"
        "done\n",
        encoding="utf-8",
        newline="\n",
    )
    environment["BASH_ENV"] = bash_path(boundary)
    write_executable(
        fake_bin / "stat",
        """
        #!/usr/bin/env bash
        if [[ "$1" == "-c" && "$2" == "%a" ]]; then
          printf '%s\n' "$FAKE_ENV_MODE"
        else
          /usr/bin/stat "$@"
        fi
        """,
    )
    write_executable(fake_bin / "flock", "#!/usr/bin/env bash\nexit 0\n")
    write_executable(fake_bin / "sleep", "#!/usr/bin/env bash\nexit 0\n")
    write_executable(fake_bin / "nproc", "#!/usr/bin/env bash\nprintf '1\\n'\n")
    return environment, fake_bin, command_log


def install_fake_deploy_boundaries(
    fake_bin: Path,
    *,
    api_changes_after_start: bool,
) -> None:
    write_executable(
        fake_bin / "df",
        """
        #!/usr/bin/env bash
        path="${@: -1}"
        available="${FAKE_OPT_FREE_MIB:-999999}"
        if [[ "$path" == "$FAKE_DOCKER_ROOT" ]]; then
          available="${FAKE_DOCKER_FREE_MIB:-999999}"
        fi
        printf 'Filesystem 1048576-blocks Used Available Capacity Mounted on\n'
        printf 'fake 1000000 1 %s 1%% %s\n' "$available" "$path"
        """,
    )
    write_executable(
        fake_bin / "curl",
        f"""
        #!/usr/bin/env bash
        output=""
        while (($#)); do
          if [[ "$1" == "--output" ]]; then
            output="$2"
            shift 2
          else
            shift
          fi
        done
        count=0
        [[ -f "$FAKE_CURL_COUNT" ]] && read -r count <"$FAKE_CURL_COUNT"
        count=$((count + 1))
        printf '%s\n' "$count" >"$FAKE_CURL_COUNT"
        if [[ "$count" -gt 1 && "{str(api_changes_after_start).lower()}" == "true" ]]; then
          printf '{{"status":"changed"}}' >"$output"
        else
          printf '{{"status":"ok"}}' >"$output"
        fi
        printf '200'
        """,
    )
    write_executable(
        fake_bin / "docker",
        f"""
        #!/usr/bin/env bash
        printf 'docker %s\n' "$*" >>"$FAKE_COMMAND_LOG"
        container_id="{'a' * 64}"
        case "$*" in
          "context show")
            printf 'default\n'
            ;;
          context\\ inspect*)
            printf '"%s"\n' "${{FAKE_DOCKER_ENDPOINT:-unix:///var/run/docker.sock}}"
            ;;
          info\\ *DockerRootDir*)
            printf '"%s"\n' "${{FAKE_DOCKER_ROOT_VALUE-$FAKE_DOCKER_ROOT}}"
            ;;
          compose*" ps -q scrob")
            printf '%s\n' "$container_id"
            ;;
          compose*" up -d --no-deps scrob")
            printf 'true\n' >"$FAKE_DOCKER_STATE"
            ;;
          compose*" stop scrob")
            printf 'false\n' >"$FAKE_DOCKER_STATE"
            ;;
          stop\\ *)
            printf 'false\n' >"$FAKE_DOCKER_STATE"
            ;;
          inspect*"Config.Image"*)
            printf '%s|watchlist-scrob|scrob\n' "{SCROB_IMAGE}"
            ;;
          inspect*"State.Health"*)
            printf 'healthy\n'
            ;;
          inspect*"State.Running"*)
            if [[ -f "$FAKE_DOCKER_STATE" ]]; then
              cat "$FAKE_DOCKER_STATE"
            else
              printf 'false\n'
            fi
            ;;
          inspect\\ *)
            exit 0
            ;;
        esac
        """,
    )


def run_fake_deploy(
    tmp_path: Path,
    *,
    env_mode: str = "600",
    api_changes_after_start: bool = False,
    docker_endpoint: str = "unix:///var/run/docker.sock",
    docker_root_value: str | None = None,
    docker_free_mib: int = 999999,
    opt_free_mib: int = 999999,
) -> tuple[subprocess.CompletedProcess[str], str]:
    script, _ = materialize_scrob_script(DEPLOY, tmp_path)
    environment, fake_bin, command_log = fake_shell_environment(
        tmp_path,
        env_mode=env_mode,
    )
    install_fake_deploy_boundaries(
        fake_bin,
        api_changes_after_start=api_changes_after_start,
    )
    docker_root = tmp_path / "docker-root"
    docker_root.mkdir()
    environment.update(
        {
            "COMPOSE_PROJECT_NAME": "hostile-project",
            "DOCKER_HOST": "",
            "FAKE_CURL_COUNT": str(tmp_path / "curl-count"),
            "FAKE_DOCKER_ENDPOINT": docker_endpoint,
            "FAKE_DOCKER_ROOT": bash_path(docker_root),
            "FAKE_DOCKER_ROOT_VALUE": (
                bash_path(docker_root) if docker_root_value is None else docker_root_value
            ),
            "FAKE_DOCKER_FREE_MIB": str(docker_free_mib),
            "FAKE_OPT_FREE_MIB": str(opt_free_mib),
        }
    )
    result = subprocess.run(
        [git_bash(), bash_path(script)],
        cwd=ROOT,
        env=environment,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    log = command_log.read_text(encoding="utf-8") if command_log.exists() else ""
    return result, log


def install_fake_backup_docker(fake_bin: Path) -> None:
    write_executable(
        fake_bin / "docker",
        f"""
        #!/usr/bin/env bash
        printf 'docker %s\n' "$*" >>"$FAKE_COMMAND_LOG"
        container_id="{'b' * 64}"
        case "$*" in
          compose*" ps -q scrob")
            printf '%s\n' "$container_id"
            ;;
          compose*)
            ;;
          inspect*"Config.Image"*)
            if [[ "$FAKE_BACKUP_SCENARIO" == "identity_mismatch" ]]; then
              printf 'ghcr.io/example/not-scrob:1\n'
            else
              printf '%s\n' "{SCROB_IMAGE}"
            fi
            ;;
          inspect*"com.docker.compose.project"*)
            printf 'watchlist-scrob|scrob\n'
            ;;
          inspect*"State.Health"*)
            starts=0
            [[ -f "$FAKE_START_COUNT" ]] && read -r starts <"$FAKE_START_COUNT"
            if [[ "$FAKE_BACKUP_SCENARIO" == "restart_retry" && "$starts" -eq 1 ]]; then
              printf 'unhealthy\n'
            else
              printf 'healthy\n'
            fi
            ;;
          inspect\\ *)
            exit 0
            ;;
          exec*" mkdir -m 0700 "*)
            printf 'created\n' >"$FAKE_TEMP_CREATED"
            ;;
          exec*"supervisorctl stop backend frontend"*)
            printf 'stopped\n' >"$FAKE_WRITERS_STOPPED"
            ;;
          exec*"supervisorctl start backend frontend"*)
            starts=0
            [[ -f "$FAKE_START_COUNT" ]] && read -r starts <"$FAKE_START_COUNT"
            starts=$((starts + 1))
            printf '%s\n' "$starts" >"$FAKE_START_COUNT"
            ;;
          exec*"supervisorctl status postgres"*)
            printf 'postgres RUNNING\n'
            ;;
          exec*" psql "*)
            printf '1|1\n'
            ;;
          exec*" pg_dump "*)
            [[ "$FAKE_BACKUP_SCENARIO" != "partial_failure" ]] || exit 9
            ;;
          exec*" sh -c "*)
            printf '0\n'
            ;;
          exec*)
            ;;
          cp\\ *)
            destination="${{@: -1}}"
            printf 'artifact' >"$destination"
            ;;
        esac
        """,
    )


def run_fake_backup(
    tmp_path: Path,
    scenario: str,
) -> tuple[subprocess.CompletedProcess[str], str, Path]:
    script, _ = materialize_scrob_script(BACKUP, tmp_path)
    environment, fake_bin, command_log = fake_shell_environment(tmp_path)
    install_fake_backup_docker(fake_bin)
    start_count = tmp_path / "start-count"
    environment.update(
        {
            "FAKE_BACKUP_SCENARIO": scenario,
            "FAKE_START_COUNT": str(start_count),
            "FAKE_TEMP_CREATED": str(tmp_path / "temp-created"),
            "FAKE_WRITERS_STOPPED": str(tmp_path / "writers-stopped"),
        }
    )
    result = subprocess.run(
        [git_bash(), bash_path(script)],
        cwd=ROOT,
        env=environment,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    log = command_log.read_text(encoding="utf-8") if command_log.exists() else ""
    return result, log, start_count


def write_restore_backup(backup_directory: Path) -> None:
    backup_directory.mkdir()
    postgres_path = backup_directory / "scrob-postgres.dump"
    app_data_path = backup_directory / "scrob-app-data.tar.gz"
    postgres_path.write_bytes(b"mock PostgreSQL custom-format backup")
    with tarfile.open(app_data_path, "w:gz") as archive:
        entry = tarfile.TarInfo("settings.json")
        content = b"{}"
        entry.size = len(content)
        archive.addfile(entry, io.BytesIO(content))

    postgres_bytes = postgres_path.read_bytes()
    app_data_bytes = app_data_path.read_bytes()
    (backup_directory / "manifest.txt").write_text(
        "\n".join(
            [
                "formatVersion=1",
                f"image={SCROB_IMAGE}",
                "postgresFile=scrob-postgres.dump",
                f"postgresSha256={hashlib.sha256(postgres_bytes).hexdigest()}",
                f"postgresSizeBytes={len(postgres_bytes)}",
                "appDataFile=scrob-app-data.tar.gz",
                f"appDataSha256={hashlib.sha256(app_data_bytes).hexdigest()}",
                f"appDataSizeBytes={len(app_data_bytes)}",
                "tableCount=1",
                "rowCount=1",
                "appFileCount=1",
                "",
            ]
        ),
        encoding="utf-8",
        newline="\n",
    )


def install_fake_restore_docker(fake_bin: Path) -> None:
    write_executable(
        fake_bin / "docker",
        r"""
        #!/usr/bin/env bash
        printf 'docker %s\n' "$*" >>"$FAKE_COMMAND_LOG"
        name="${@: -1}"
        case "$*" in
          image\ inspect\ *)
            ;;
          network\ create\ *)
            ;;
          network\ inspect\ *)
            printf 'true|%s\n' "${name%-network}"
            ;;
          network\ rm\ *)
            ;;
          volume\ create\ *)
            ;;
          volume\ inspect\ *)
            prefix="${name%-app-data}"
            [[ "$prefix" != "$name" ]] || prefix="${name%-postgres-data}"
            printf '%s\n' "$prefix"
            ;;
          volume\ rm\ *)
            ;;
          inspect*"io.watchlist.scrob.restore"*)
            printf '%s\n' "${name%-service}"
            ;;
          inspect*"State.Health"*)
            printf 'unhealthy\n'
            ;;
          run\ *)
            ;;
          rm\ -f\ *)
            ;;
        esac
        """,
    )


def run_fake_restore(
    tmp_path: Path,
) -> tuple[subprocess.CompletedProcess[str], str]:
    script, _ = materialize_scrob_script(RESTORE, tmp_path)
    backup_directory = tmp_path / "backup"
    write_restore_backup(backup_directory)
    environment, fake_bin, command_log = fake_shell_environment(tmp_path)
    install_fake_restore_docker(fake_bin)
    result = subprocess.run(
        [git_bash(), bash_path(script), bash_path(backup_directory)],
        cwd=ROOT,
        env=environment,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    log = command_log.read_text(encoding="utf-8") if command_log.exists() else ""
    return result, log


def test_deploy_pins_project_and_darkens_after_post_start_gate_failure(
    tmp_path: Path,
) -> None:
    result, log = run_fake_deploy(
        tmp_path,
        api_changes_after_start=True,
    )

    assert result.returncode != 0
    compose_calls = [
        line for line in log.splitlines() if line.startswith("docker compose ")
    ]
    assert compose_calls
    assert all("--project-name watchlist-scrob" in line for line in compose_calls)
    assert any("up -d --no-deps scrob" in line for line in compose_calls)
    assert any("stop scrob" in line for line in compose_calls)
    assert "hostile-project" not in log


def test_deploy_rejects_world_readable_env_before_any_docker_action(
    tmp_path: Path,
) -> None:
    result, log = run_fake_deploy(tmp_path, env_mode="644")

    assert result.returncode != 0
    assert log == ""
    assert "mode 0600" in result.stderr


def test_deploy_gates_the_docker_root_even_when_opt_is_roomy(tmp_path: Path) -> None:
    result, log = run_fake_deploy(
        tmp_path,
        docker_free_mib=100,
        opt_free_mib=999999,
    )

    assert result.returncode != 0
    assert "Docker data-root free-disk gate failed" in result.stderr
    assert "up -d --no-deps scrob" not in log


@pytest.mark.parametrize(
    ("endpoint", "root_value", "expected_error"),
    [
        ("tcp://192.168.50.20:2375", None, "local Docker endpoint"),
        ("unix:///var/run/docker.sock", "", "Docker data-root"),
        ("unix:///var/run/docker.sock", "relative/docker", "Docker data-root"),
    ],
)
def test_deploy_rejects_remote_or_invalid_docker_storage_authority(
    tmp_path: Path,
    endpoint: str,
    root_value: str | None,
    expected_error: str,
) -> None:
    result, log = run_fake_deploy(
        tmp_path,
        docker_endpoint=endpoint,
        docker_root_value=root_value,
    )

    assert result.returncode != 0
    assert expected_error in result.stderr
    assert "up -d --no-deps scrob" not in log


def test_backup_identity_mismatch_performs_no_container_action(tmp_path: Path) -> None:
    result, log, _ = run_fake_backup(tmp_path, "identity_mismatch")

    assert result.returncode != 0
    assert "docker exec " not in log
    assert "docker stop " not in log
    assert "supervisorctl start" not in log
    assert "rm -rf" not in log


def test_partial_backup_restarts_and_cleans_only_approved_container_id(
    tmp_path: Path,
) -> None:
    result, log, start_count = run_fake_backup(tmp_path, "partial_failure")
    approved_id = "b" * 64

    assert result.returncode != 0
    assert start_count.read_text(encoding="utf-8").strip() == "1"
    assert f"docker exec {approved_id} supervisorctl start backend frontend" in log
    assert f"docker exec {approved_id} rm -rf -- /tmp/watchlist-scrob-backup-" in log
    assert "docker exec watchlist-scrob " not in log


def test_failed_first_recovery_is_retried_but_backup_remains_failed(
    tmp_path: Path,
) -> None:
    result, log, start_count = run_fake_backup(tmp_path, "restart_retry")
    approved_id = "b" * 64

    assert result.returncode != 0
    assert start_count.read_text(encoding="utf-8").strip() == "2"
    assert log.count(
        f"docker exec {approved_id} supervisorctl start backend frontend"
    ) == 2
    assert "backupPath=" not in result.stdout


def test_failed_restore_cleans_only_its_labeled_temporary_resources(
    tmp_path: Path,
) -> None:
    result, log = run_fake_restore(tmp_path)

    assert result.returncode != 0
    assert "Temporary Scrob did not become healthy" in result.stderr
    network_match = re.search(
        r"docker network create .* "
        r"(watchlist-scrob-restore-[0-9]{8}T[0-9]{6}Z-[0-9]+)-network",
        log,
    )
    assert network_match is not None
    prefix = network_match.group(1)
    assert "--internal" in network_match.group(0)
    assert f"--network {prefix}-network" in log
    assert "--publish 127.0.0.1::7330" in log
    assert f"docker rm -f {prefix}-service" in log
    assert f"docker network rm {prefix}-network" in log
    assert f"docker volume rm {prefix}-app-data" in log
    assert f"docker volume rm {prefix}-postgres-data" in log
    assert APP_VOLUME not in log
    assert POSTGRES_VOLUME not in log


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
