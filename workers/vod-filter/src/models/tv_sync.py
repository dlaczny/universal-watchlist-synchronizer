"""Immutable, validated input types for the backend TV sync export."""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime


@dataclass(frozen=True)
class TvAvailability:
    state: str
    region: str
    fetched_at: datetime | None


@dataclass(frozen=True)
class TvEpisode:
    tmdb_episode_id: int
    season_number: int
    episode_number: int
    tvdb_id: int | None
    first_aired: datetime | None
    watched: bool
    last_watched_at: datetime | None


@dataclass(frozen=True)
class TvSeason:
    season_number: int
    availability: TvAvailability
    episodes: tuple[TvEpisode, ...]
    search_aired_unwatched_episode_numbers: tuple[int, ...] = ()


@dataclass(frozen=True)
class TvShow:
    tmdb_id: int
    tvdb_id: int | None
    title: str
    availability: TvAvailability
    seasons: tuple[TvSeason, ...]
    next_episode_season: int | None = None
    imdb_id: str | None = None
    identity_status: str = "verified"
    scrob_watchlist: bool = True
    scrob_next_up: bool = False
    lifecycle_state: str = "active"
    source_status: str = "unknown"
    any_regular_season_availability: str = "uncertain"
    lifecycle_version: int = 1
    aired: int = 0
    completed: int = 0
    blockers: tuple[str, ...] = ()


@dataclass(frozen=True)
class TvSnapshot:
    schema_version: str
    generation_id: str
    published_at: datetime
    generated_at: datetime
    kind: str
    destination_capable: bool
    shows: tuple[TvShow, ...]
    scrob_watchlist_count: int = 0
    completed_history_count: int = 0
    next_up_count: int = 0
    health_reasons: tuple[str, ...] = ()
