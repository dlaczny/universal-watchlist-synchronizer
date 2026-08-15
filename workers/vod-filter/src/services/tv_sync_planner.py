"""Deterministic, side-effect-free planner for TV destination reconciliation."""

from __future__ import annotations

import hashlib
from dataclasses import dataclass, replace
from types import MappingProxyType

from src.clients.plex_tv_client import VerifiedTvIdentity
from src.models.tv_destination import TvCollectedState, TvDecision, TvPlan
from src.models.tv_sync import TvSeason, TvShow


def build_tv_plan(collected: TvCollectedState) -> TvPlan:
    """Plan the complete exact-identity destination difference without side effects."""
    if collected.snapshot is None:
        return TvPlan(None, (), MappingProxyType({}), collected.collection_errors, False)

    decisions: list[TvDecision] = []
    selected: dict[int, int] = {}
    sonarr_by_tvdb = _by_tvdb(collected.sonarr_series)
    ownership = {(item.destination, item.tvdb_id): item for item in collected.ownership}
    watchlist, watchlist_unsafe = _plex_observations(
        collected.plex_watchlist,
        "watchlist",
    )
    library, library_unsafe = _plex_observations(
        collected.plex_library_identities,
        "library",
    )
    verified_shows: dict[int, TvShow] = {}
    quarantined_tvdb_ids: set[int] = set()
    source_identity_unresolved = False
    for show in sorted(collected.snapshot.shows, key=lambda item: item.tmdb_id):
        if show.identity_status == "verified" and show.tvdb_id is not None:
            verified_shows[show.tvdb_id] = show
            continue
        reason = {
            "missing": "identity_missing_tvdb_no_destination_mutation",
            "conflict": "identity_conflict_no_destination_mutation",
        }.get(show.identity_status, "identity_unverified_no_destination_mutation")
        source_identity_unresolved = True
        if show.tvdb_id is not None:
            quarantined_tvdb_ids.add(show.tvdb_id)
        selected_season = _selected_season(show, collected.snapshot.generated_at)
        evidence = _decision_evidence(
            show,
            library_present=show.tvdb_id in library,
            watchlist_present=show.tvdb_id in watchlist,
            identity_outcome=show.identity_status,
            selected_season=selected_season,
        )
        for destination in ("sonarr", "plex_watchlist"):
            decisions.append(
                _decision(
                    collected.snapshot.generation_id,
                    destination,
                    show.tvdb_id,
                    selected_season.season_number if selected_season is not None else None,
                    "preserve",
                    reason,
                    tmdb_id=show.tmdb_id,
                    imdb_id=show.imdb_id,
                    identity_key=f"tmdb-{show.tmdb_id}",
                    **evidence,
                )
            )

    for show in verified_shows.values():
        decisions.extend(
            _plan_sonarr(
                collected.snapshot.generation_id,
                show,
                sonarr_by_tvdb.get(show.tvdb_id),
                ownership.get(("sonarr", show.tvdb_id)),
                collected.sonarr_episode_ids_by_tvdb,
                collected.snapshot.generated_at,
                selected,
                library_present=show.tvdb_id in library,
                watchlist_present=show.tvdb_id in watchlist,
            )
        )
    for observation in (*watchlist_unsafe, *library_unsafe):
        if observation.identity is not None:
            quarantined_tvdb_ids.add(observation.identity.tvdb_id)
        observed_tvdb_id = (
            observation.identity.tvdb_id if observation.identity is not None else None
        )
        show = verified_shows.get(observed_tvdb_id) if observed_tvdb_id is not None else None
        selected_number = selected.get(observed_tvdb_id) if observed_tvdb_id is not None else None
        selected_season = _season_by_number(show, selected_number)
        decisions.append(
            _decision(
                collected.snapshot.generation_id,
                "plex_watchlist",
                observation.identity.tvdb_id if observation.identity is not None else None,
                None,
                "preserve",
                f"plex_{observation.source}_identity_{observation.identity_status}",
                identity_key=observation.safe_key,
                **_decision_evidence(
                    show,
                    library_present=False,
                    watchlist_present=False,
                    identity_outcome=observation.identity_status,
                    selected_season=selected_season,
                ),
            )
        )

    all_tvdb_ids = sorted(set(verified_shows) | set(watchlist) | set(library))
    for tvdb_id in all_tvdb_ids:
        show = verified_shows.get(tvdb_id)
        current = watchlist.get(tvdb_id)
        local = library.get(tvdb_id)
        decisions.append(
            _plan_plex(
                collected.snapshot.generation_id,
                tvdb_id,
                show,
                current,
                local,
                quarantined=tvdb_id in quarantined_tvdb_ids,
                current_identity_unresolved=bool(watchlist_unsafe),
                desired_identity_unresolved=(
                    source_identity_unresolved or bool(library_unsafe)
                ),
                selected_season_number=selected.get(tvdb_id),
            )
        )

    decisions.sort(key=_decision_sort_key)
    return TvPlan(
        generation_id=collected.snapshot.generation_id,
        decisions=tuple(decisions),
        selected_season_by_tvdb=MappingProxyType(dict(selected)),
        collection_errors=collected.collection_errors,
        applyable=not collected.collection_errors,
    )


def _plan_sonarr(
    generation_id: str,
    show: TvShow,
    existing: object | None,
    owner: object | None,
    episode_mappings: tuple[tuple[int, int, int, int], ...],
    generated_at,
    selected: dict[int, int],
    *,
    library_present: bool,
    watchlist_present: bool,
) -> list[TvDecision]:
    tvdb_id = show.tvdb_id
    if tvdb_id is None:
        return []
    if show.lifecycle_state == "source_removed":
        evidence = _decision_evidence(
            show,
            library_present=library_present,
            watchlist_present=watchlist_present,
            identity_outcome="verified",
            selected_season=None,
        )
        return [
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                None,
                "skip",
                "source_removed_no_sonarr_mutation",
                **evidence,
            )
        ]

    season = _selected_season(show, generated_at)
    evidence = _decision_evidence(
        show,
        library_present=library_present,
        watchlist_present=watchlist_present,
        identity_outcome="verified",
        selected_season=season,
    )
    if season is None:
        return [
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                None,
                "preserve",
                "selected_season_unavailable",
                **evidence,
            )
        ]
    selected[tvdb_id] = season.season_number
    if existing is not None and owner is None:
        return [
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                season.season_number,
                "sonarr_adoption_candidate",
                "existing_sonarr_series_not_owned",
                **evidence,
            )
        ]
    if season.availability.state in {"unknown", "stale"}:
        return [
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                season.season_number,
                "preserve",
                f"sonarr_provider_availability_{season.availability.state}",
                **evidence,
            )
        ]
    if season.availability.state != "confirmed_unavailable":
        return [
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                season.season_number,
                "skip",
                "selected_season_available_no_sonarr_mutation",
                **evidence,
            )
        ]

    decisions: list[TvDecision] = []
    if existing is None:
        decisions.extend(
            (
                _decision(
                    generation_id,
                    "sonarr",
                    tvdb_id,
                    season.season_number,
                    "sonarr_add",
                    "selected_season_confirmed_unavailable",
                    **evidence,
                ),
                _decision(
                    generation_id,
                    "sonarr",
                    tvdb_id,
                    season.season_number,
                    "sonarr_monitor_season",
                    "selected_season_confirmed_unavailable",
                    **evidence,
                ),
            )
        )
    else:
        if not existing.monitored:
            decisions.append(
                _decision(
                    generation_id,
                    "sonarr",
                    tvdb_id,
                    season.season_number,
                    "sonarr_monitor_series",
                    "selected_season_confirmed_unavailable",
                    **evidence,
                )
            )
        if not existing.seasons.get(season.season_number, False):
            decisions.append(
                _decision(
                    generation_id,
                    "sonarr",
                    tvdb_id,
                    season.season_number,
                    "sonarr_monitor_season",
                    "selected_season_confirmed_unavailable",
                    **evidence,
                )
            )
    aired_unwatched_positions = _aired_unwatched_episode_positions(season, generated_at)
    if aired_unwatched_positions:
        sonarr_episode_ids = _sonarr_episode_ids(
            episode_mappings,
            tvdb_id,
            aired_unwatched_positions,
        )
        decisions.append(
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                season.season_number,
                "sonarr_search_episodes" if sonarr_episode_ids is not None else "skip",
                "selected_season_aired_unwatched_episodes"
                if sonarr_episode_ids is not None
                else "sonarr_episode_ids_unavailable",
                sonarr_episode_ids or (),
                **evidence,
            )
        )
    if not decisions:
        decisions.append(
            _decision(
                generation_id,
                "sonarr",
                tvdb_id,
                season.season_number,
                "keep",
                "selected_season_sonarr_satisfied",
                **evidence,
            )
        )
    return decisions


@dataclass(frozen=True)
class _PlexObservation:
    source: str
    safe_key: str
    identity: VerifiedTvIdentity | None
    title: str | None
    identity_status: str


def _plex_observations(
    rows,
    source: str,
) -> tuple[dict[int, _PlexObservation], tuple[_PlexObservation, ...]]:
    observations: list[_PlexObservation] = []
    for index, row in enumerate(sorted(rows, key=_raw_plex_row_sort_key)):
        if isinstance(row, VerifiedTvIdentity):
            identity = row
            title = None
            status = "verified"
            target_id = f"legacy-{source}-{identity.tvdb_id}"
        else:
            identity = getattr(row, "identity", None)
            title = getattr(row, "title", None)
            status = getattr(row, "identity_status", "verified")
            target_id = str(getattr(row, "target_id", f"{source}-{index}"))
        if not isinstance(identity, VerifiedTvIdentity):
            identity = None
        if status not in {"verified", "missing", "conflict", "ambiguous"}:
            status = "conflict"
        if status == "verified" and identity is None:
            status = "missing"
        if not isinstance(title, str) or not title.strip():
            title = None
        else:
            title = title.strip()
        identity_key = (
            f"{identity.tvdb_id}|{identity.tmdb_id or 0}|{identity.imdb_id or ''}"
            if identity is not None
            else "unidentified"
        )
        digest = hashlib.sha256(
            f"{source}|{target_id}|{status}|{identity_key}".encode("utf-8")
        ).hexdigest()[:16]
        observations.append(
            _PlexObservation(source, f"plex-{source}-{digest}", identity, title, status)
        )

    counts: dict[int, int] = {}
    for row in observations:
        if row.identity_status == "verified" and row.identity is not None:
            counts[row.identity.tvdb_id] = counts.get(row.identity.tvdb_id, 0) + 1
    normalized = [
        replace(row, identity_status="ambiguous")
        if row.identity is not None and counts.get(row.identity.tvdb_id, 0) > 1
        else row
        for row in observations
    ]
    exact = {
        row.identity.tvdb_id: row
        for row in normalized
        if row.identity_status == "verified" and row.identity is not None
    }
    unsafe = tuple(
        sorted(
            (row for row in normalized if row.identity_status != "verified"),
            key=lambda item: item.safe_key,
        )
    )
    return exact, unsafe


def _raw_plex_row_sort_key(row):
    identity = row if isinstance(row, VerifiedTvIdentity) else getattr(row, "identity", None)
    return (
        identity is None,
        identity.tvdb_id if isinstance(identity, VerifiedTvIdentity) else 0,
        identity.tmdb_id or 0 if isinstance(identity, VerifiedTvIdentity) else 0,
        identity.imdb_id or "" if isinstance(identity, VerifiedTvIdentity) else "",
        str(getattr(row, "identity_status", "verified")),
        str(getattr(row, "target_id", "")),
    )


def _plan_plex(
    generation_id: str,
    tvdb_id: int,
    show: TvShow | None,
    current: _PlexObservation | None,
    local: _PlexObservation | None,
    *,
    quarantined: bool,
    current_identity_unresolved: bool,
    desired_identity_unresolved: bool,
    selected_season_number: int | None,
) -> TvDecision:
    identities = [
        identity
        for identity in (
            VerifiedTvIdentity(tvdb_id, show.tmdb_id, show.imdb_id)
            if show is not None
            else None,
            current.identity if current is not None else None,
            local.identity if local is not None else None,
        )
        if identity is not None
    ]
    compatible = _compatible_identity_set(identities)
    selected_season = _season_by_number(show, selected_season_number)
    if quarantined or not compatible:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "preserve",
            "plex_identity_conflict" if not quarantined else "plex_identity_quarantined",
            **_decision_evidence(
                show,
                library_present=local is not None,
                watchlist_present=current is not None,
                identity_outcome="quarantined" if quarantined else "conflict",
                selected_season=selected_season,
            ),
        )

    in_source = show is not None and (show.scrob_watchlist or show.scrob_next_up)
    available = show is not None and show.any_regular_season_availability == "available"
    uncertain = show is not None and show.any_regular_season_availability == "uncertain"
    desired = local is not None or (in_source and available)
    expected = identities[0] if identities else None
    tmdb_id = expected.tmdb_id if expected is not None else None
    imdb_id = expected.imdb_id if expected is not None else None
    evidence = _decision_evidence(
        show,
        library_present=local is not None,
        watchlist_present=current is not None,
        identity_outcome="verified",
        selected_season=selected_season,
    )

    if desired and current is not None:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "keep",
            "plex_watchlist_desired",
            tmdb_id=tmdb_id,
            imdb_id=imdb_id,
            **evidence,
        )
    if desired and current_identity_unresolved:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "preserve",
            "plex_current_identity_unresolved",
            tmdb_id=tmdb_id,
            imdb_id=imdb_id,
            **evidence,
        )
    if desired:
        title = show.title.strip() if show is not None and show.title.strip() else None
        if title is None and local is not None:
            title = local.title
        if title is None:
            return _decision(
                generation_id,
                "plex_watchlist",
                tvdb_id,
                selected_season_number,
                "preserve",
                "plex_library_title_unavailable"
                if local is not None
                else "plex_discovery_title_unavailable",
                tmdb_id=tmdb_id,
                imdb_id=imdb_id,
                **evidence,
            )
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "plex_add",
            "plex_watchlist_desired",
            tmdb_id=tmdb_id,
            imdb_id=imdb_id,
            title=title,
            **evidence,
        )
    if in_source and uncertain:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "preserve",
            "plex_provider_availability_uncertain",
            tmdb_id=tmdb_id,
            imdb_id=imdb_id,
            **evidence,
        )
    if current is not None and desired_identity_unresolved:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "preserve",
            "plex_desired_identity_unresolved",
            tmdb_id=current.identity.tmdb_id if current.identity is not None else None,
            imdb_id=current.identity.imdb_id if current.identity is not None else None,
            **evidence,
        )
    if current is not None:
        return _decision(
            generation_id,
            "plex_watchlist",
            tvdb_id,
            selected_season_number,
            "plex_remove",
            "plex_watchlist_not_desired",
            tmdb_id=current.identity.tmdb_id if current.identity is not None else None,
            imdb_id=current.identity.imdb_id if current.identity is not None else None,
            **evidence,
        )
    return _decision(
        generation_id,
        "plex_watchlist",
        tvdb_id,
        selected_season_number,
        "skip",
        "plex_watchlist_absent_not_desired",
        tmdb_id=tmdb_id,
        imdb_id=imdb_id,
        **evidence,
    )


def _compatible_identity_set(identities: list[VerifiedTvIdentity]) -> bool:
    for index, left in enumerate(identities):
        for right in identities[index + 1 :]:
            if left.tvdb_id != right.tvdb_id:
                return False
            if (
                left.tmdb_id is not None
                and right.tmdb_id is not None
                and left.tmdb_id != right.tmdb_id
            ):
                return False
            if (
                left.imdb_id is not None
                and right.imdb_id is not None
                and left.imdb_id != right.imdb_id
            ):
                return False
    return True


def _decision_sort_key(item: TvDecision):
    if item.destination == "plex_watchlist":
        action_priority = {"plex_add": 0, "plex_remove": 1}.get(item.action, 2)
        return (0, action_priority, item.tvdb_id is None, item.tvdb_id or 0, item.action_id)
    sonarr_priority = {
        "sonarr_adoption_candidate": 0,
        "sonarr_add": 1,
        "sonarr_monitor_series": 2,
        "sonarr_monitor_season": 3,
        "sonarr_search_episodes": 4,
    }.get(item.action, 5)
    return (1, sonarr_priority, item.tvdb_id is None, item.tvdb_id or 0, item.action_id)


def _selected_season(show: TvShow, generated_at) -> TvSeason | None:
    regular = sorted(show.seasons, key=lambda item: item.season_number)
    if not regular:
        return None
    unstarted = not any(
        episode.watched for season in regular for episode in season.episodes
    )
    if unstarted and show.scrob_watchlist:
        return next((season for season in regular if season.season_number == 1), None)
    if show.scrob_next_up and show.next_episode_season is not None:
        return next(
            (
                season
                for season in regular
                if season.season_number == show.next_episode_season
            ),
            None,
        )
    if unstarted:
        return None
    completed = [
        season.season_number
        for season in regular
        if season.episodes and all(episode.watched for episode in season.episodes)
    ]
    latest_completed = max(completed, default=0)
    next_season = next(
        (season for season in regular if season.season_number > latest_completed),
        None,
    )
    if next_season is not None and any(_is_aired(episode, generated_at) for episode in next_season.episodes):
        return next_season
    return None


def _season_by_number(show: TvShow | None, season_number: int | None) -> TvSeason | None:
    if show is None or season_number is None:
        return None
    return next(
        (season for season in show.seasons if season.season_number == season_number),
        None,
    )


def _decision_evidence(
    show: TvShow | None,
    *,
    library_present: bool,
    watchlist_present: bool,
    identity_outcome: str,
    selected_season: TvSeason | None,
) -> dict[str, object]:
    return {
        "identity_outcome": identity_outcome,
        "plex_library_present": library_present,
        "scrob_watchlist": show.scrob_watchlist if show is not None else False,
        "scrob_next_up": show.scrob_next_up if show is not None else False,
        "plex_watchlist_present": watchlist_present,
        "any_regular_season_availability": (
            show.any_regular_season_availability
            if show is not None
            else "not_applicable"
        ),
        "selected_season_availability": (
            selected_season.availability.state
            if selected_season is not None
            else "not_selected"
        ),
    }


def _aired_unwatched_episode_positions(
    season: TvSeason,
    generated_at,
) -> tuple[tuple[int, int], ...]:
    return tuple(
        sorted(
            {
                (episode.season_number, episode.episode_number)
                for episode in season.episodes
                if not episode.watched
                and _is_aired(episode, generated_at)
            }
        )
    )


def _sonarr_episode_ids(
    mappings: tuple[tuple[int, int, int, int], ...],
    show_tvdb_id: int,
    episode_positions: tuple[tuple[int, int], ...],
) -> tuple[int, ...] | None:
    mapping = {
        (season_number, episode_number): sonarr_episode_id
        for mapped_show_tvdb_id, season_number, episode_number, sonarr_episode_id in mappings
        if mapped_show_tvdb_id == show_tvdb_id
    }
    if not all(position in mapping for position in episode_positions):
        return None
    return tuple(sorted(mapping[position] for position in episode_positions))


def _is_aired(episode, generated_at) -> bool:
    return episode.first_aired is not None and episode.first_aired <= generated_at


def _by_tvdb(rows: tuple[object, ...]) -> dict[int, object]:
    result: dict[int, object] = {}
    for row in rows:
        tvdb_id = getattr(row, "tvdb_id", None)
        if tvdb_id is None:
            tvdb_id = getattr(getattr(row, "identity", None), "tvdb_id", None)
        if isinstance(tvdb_id, int) and not isinstance(tvdb_id, bool) and tvdb_id > 0:
            result[tvdb_id] = row
    return result


def _decision(
    generation_id: str,
    destination: str,
    tvdb_id: int | None,
    season_number: int | None,
    action: str,
    reason: str,
    episode_numbers: tuple[int, ...] = (),
    tmdb_id: int | None = None,
    imdb_id: str | None = None,
    title: str | None = None,
    identity_key: str | None = None,
    identity_outcome: str = "unknown",
    plex_library_present: bool = False,
    scrob_watchlist: bool = False,
    scrob_next_up: bool = False,
    plex_watchlist_present: bool = False,
    any_regular_season_availability: str = "not_applicable",
    selected_season_availability: str = "not_selected",
) -> TvDecision:
    season_part = 0 if destination == "plex_watchlist" else season_number or 0
    action_identity = identity_key or str(tvdb_id or 0)
    return TvDecision(
        action_id=f"{generation_id}:{destination}:{action_identity}:{season_part}:{action}",
        destination=destination,  # type: ignore[arg-type]
        action=action,  # type: ignore[arg-type]
        tvdb_id=tvdb_id,
        selected_season_number=season_number,
        reason=reason,
        episode_numbers=episode_numbers,
        tmdb_id=tmdb_id,
        imdb_id=imdb_id,
        title=title,
        identity_outcome=identity_outcome,
        plex_library_present=plex_library_present,
        scrob_watchlist=scrob_watchlist,
        scrob_next_up=scrob_next_up,
        plex_watchlist_present=plex_watchlist_present,
        any_regular_season_availability=any_regular_season_availability,
        selected_season_availability=selected_season_availability,
    )
