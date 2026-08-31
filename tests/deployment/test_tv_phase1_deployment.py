from __future__ import annotations

import json
from pathlib import Path
import re

import yaml


ROOT = Path(__file__).resolve().parents[2]
BACKEND_COMPOSE = ROOT / "deploy" / "backend" / "compose.yaml"
PRODUCTION_COMPOSE = ROOT / "deploy" / "production" / "compose.yaml"
APPSETTINGS = ROOT / "backend" / "src" / "Watchlist.Api" / "appsettings.json"
LOCAL_APPSETTINGS = (
    ROOT / "backend" / "src" / "Watchlist.Api" / "appsettings.Development.Local.example.json"
)
DOCKERFILE = ROOT / "backend" / "src" / "Watchlist.Api" / "Dockerfile"
DEPLOY_SCRIPT = ROOT / "scripts" / "deploy-movie-sync.sh"
CI_WORKFLOW = ROOT / ".github" / "workflows" / "movie-ci.yml"
EXAMPLES = (
    ROOT / "deploy" / "backend" / "watchlist-backend.env.example",
    ROOT / "deploy" / "production" / "backend.env.example",
    ROOT / "deploy" / "production" / "worker.env.example",
    ROOT / "deploy" / "local-cd" / "watchlist-deploy.env.example",
)
TV_GATES = (
    "TRAKT_HISTORY_SYNC_APPLY",
    "TV_SYNC_APPLY",
    "TV_SYNC_ADOPT_EXISTING_DESTINATIONS",
    "TV_SYNC_ALLOW_SEASON_FILE_DELETION",
    "TV_SYNC_ALLOW_TERMINAL_SERIES_DELETION",
    "TV_SYNC_ALLOW_NO_RECYCLE_BIN_DELETE",
)
TV_RUNTIME_GATES = (
    "TV_SYNC_ENABLED",
    "TV_SYNC_APPLY",
    "TV_SYNC_ADOPT_EXISTING_DESTINATIONS",
)
TV_PERMANENTLY_DISABLED_GATES = tuple(gate for gate in TV_GATES if gate not in TV_RUNTIME_GATES)


def env_values(path: Path) -> dict[str, str]:
    values: dict[str, str] = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        if "=" in line and not line.lstrip().startswith("#"):
            key, value = line.split("=", 1)
            values[key] = value
    return values


def nested_values(value: object, prefix: str = "") -> dict[str, object]:
    if not isinstance(value, dict):
        return {prefix: value}

    return {
        key: nested
        for name, child in value.items()
        for key, nested in nested_values(child, f"{prefix}{name}").items()
    }


def read_compose(path: Path) -> dict[str, object]:
    content = yaml.safe_load(path.read_text(encoding="utf-8"))
    assert isinstance(content, dict)
    return content


def test_tv_phase_one_deployment_contract_is_secret_safe_and_mutation_locked() -> None:
    backend_compose = read_compose(BACKEND_COMPOSE)
    production_compose = read_compose(PRODUCTION_COMPOSE)
    dockerfile = DOCKERFILE.read_text(encoding="utf-8")
    deploy_script = DEPLOY_SCRIPT.read_text(encoding="utf-8")
    workflow = CI_WORKFLOW.read_text(encoding="utf-8")
    settings = json.loads(APPSETTINGS.read_text(encoding="utf-8"))
    local_settings = json.loads(LOCAL_APPSETTINGS.read_text(encoding="utf-8"))

    backend_api = backend_compose["services"]["watchlist-api"]
    production_api = production_compose["services"]["watchlist-api"]
    production_worker = production_compose["services"]["movie-sync-worker"]
    assert backend_api["env_file"] == ["${WATCHLIST_BACKEND_ENV_FILE:-./watchlist-backend.env}"]
    assert "volumes" not in backend_api
    assert "volumes" not in backend_compose
    assert "volumes" not in production_api
    assert production_api["user"] == "${WATCHLIST_RUNTIME_UID:-10001}:${WATCHLIST_RUNTIME_GID:-10001}"
    backend_gates = tuple(gate for gate in TV_GATES if gate != "TRAKT_HISTORY_SYNC_APPLY")
    for service in (backend_api, production_api):
        assert service["environment"].items() >= {
            gate: "false" for gate in backend_gates
        }.items()
        assert "TRAKT_HISTORY_SYNC_APPLY" not in service["environment"]
    assert production_worker["environment"].items() >= {
        gate: "false" for gate in TV_PERMANENTLY_DISABLED_GATES
    }.items()
    for gate in TV_RUNTIME_GATES:
        assert production_worker["environment"][gate] == f"${{{gate}:-false}}"
    assert ":/app/tv-ro" not in PRODUCTION_COMPOSE.read_text(encoding="utf-8")
    assert "sync_tv.py" in (ROOT / "workers" / "vod-filter" / "Dockerfile").read_text(encoding="utf-8")
    assert "/var/lib/watchlist/keyring" not in dockerfile
    assert "data-protection-keys" not in deploy_script
    assert "KEYRING_DIR" not in deploy_script

    assert "DataProtection" not in settings
    assert "Trakt" not in settings
    assert settings["Scrob"] == {
        "BaseUrl": "https://scrob.example.invalid",
        "AllowPrivateLanHttp": False,
        "ApiKey": "",
        "ListId": 0,
        "SourcePollInterval": "00:05:00",
        "FullSyncInterval": "06:00:00",
        "MaximumStartupJitter": "00:00:30",
        "HttpTimeout": "00:00:30",
        "HistoryPageSize": 100,
        "MaximumHistoryPages": 1000,
        "MaximumHistoryItems": 100000,
        "MaximumNextUpItems": 10000,
        "MaximumResponseBytes": 16777216,
    }
    assert settings["TvGenerationRetention"] == {
        "MaxAge": "7.00:00:00",
        "MaxGenerations": 48,
        "OrphanGracePeriod": "1.00:00:00",
    }
    assert settings["Tmdb"]["ProviderRegion"] == "PL"
    assert settings["Tmdb"]["OwnedProviderIds"] == [119, 1899, 1773]
    assert settings["Tmdb"]["ProviderCacheLifetime"] == "1.00:00:00"
    assert settings["Tmdb"]["MetadataRefreshInterval"] == "1.00:00:00"
    assert "DataProtection" not in local_settings
    assert local_settings["Scrob"]["BaseUrl"] == "http://192.168.50.163:7330"
    assert local_settings["Scrob"]["AllowPrivateLanHttp"] is True
    assert settings["MongoDb"].items() >= {
        "TraktConnectionsCollectionName": "trakt_connections",
        "TvShowsCollectionName": "tv_shows",
        "TvLifecycleEventsCollectionName": "tv_lifecycle_events",
        "TvSyncManifestsCollectionName": "tv_sync_manifests",
    }.items()

    backend_env = env_values(EXAMPLES[0])
    production_backend_env = env_values(EXAMPLES[1])
    worker_env = env_values(EXAMPLES[2])
    for env in (backend_env, production_backend_env):
        assert "DataProtection__KeyRingPath" not in env
        assert "Trakt__ClientId" not in env
        assert "Trakt__ClientSecret" not in env
        assert env["Tmdb__ProviderRegion"] == "PL"
        assert [env[f"Tmdb__OwnedProviderIds__{index}"] for index in range(3)] == ["119", "1899", "1773"]
        assert env["Tmdb__ProviderCacheLifetime"] == "1.00:00:00"
        assert env["Tmdb__MetadataRefreshInterval"] == "1.00:00:00"
        assert env["Scrob__BaseUrl"] == "http://192.168.50.163:7330"
        assert env["Scrob__AllowPrivateLanHttp"] == "true"
        assert env["Scrob__ApiKey"] == ""
        assert env["Scrob__ListId"] == ""
        assert env["Scrob__SourcePollInterval"] == "00:05:00"
        assert env["Scrob__FullSyncInterval"] == "06:00:00"
        assert env["Scrob__MaximumStartupJitter"] == "00:00:30"
        for gate in backend_gates:
            assert env[gate] == "false"
        assert "TRAKT_HISTORY_SYNC_APPLY" not in env
    for gate in TV_GATES:
        assert worker_env[gate] == "false"
    assert worker_env["TV_SYNC_ENABLED"] == "false"

    sensitive_keys = re.compile(r"(?:token|api[_-]?key|sync[_-]?key|clientsecret)", re.IGNORECASE)
    for example in EXAMPLES:
        for key, value in env_values(example).items():
            if sensitive_keys.search(key):
                assert value == "", f"{example.name} commits a usable value for {key}"
    for key, value in nested_values(local_settings).items():
        if sensitive_keys.search(key):
            assert value == "", f"{LOCAL_APPSETTINGS.name} commits a usable value for {key}"

    assert "dotnet test backend/Watchlist.sln --configuration Release --no-restore" in workflow
    assert "working-directory: workers/vod-filter" in workflow
    assert "python -m pytest -q" in workflow
    assert "sync_tv.py" in workflow
    assert 'python -m pip install "pytest>=8.0.0" "PyYAML>=6.0.0"' in workflow
    assert "python -m pytest tests/deployment/test_tv_phase1_deployment.py -q" in workflow
