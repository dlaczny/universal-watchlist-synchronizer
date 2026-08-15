from __future__ import annotations

import sys
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

import pytest


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.clients.plex_tv_client import PlexTvShow, VerifiedTvIdentity
from src.clients.sonarr_tv_client import SonarrSeries
from src.models.tv_destination import TvCollectedState, TvOwnership
from src.models.tv_sync import TvAvailability, TvEpisode, TvSeason, TvShow, TvSnapshot
from src.services.tv_sync_planner import build_tv_plan


NOW = datetime(2026, 7, 26, tzinfo=timezone.utc)


@dataclass(frozen=True)
class LibraryShow:
    target_id: str
    identity: VerifiedTvIdentity
    title: str | None
    identity_status: str = "verified"


def episode(
    season_number: int,
    episode_number: int,
    watched: bool = False,
    *,
    first_aired: datetime | None = NOW,
    tvdb_id: int | None = None,
) -> TvEpisode:
    return TvEpisode(
        tmdb_episode_id=season_number * 100 + episode_number,
        season_number=season_number,
        episode_number=episode_number,
        tvdb_id=tvdb_id if tvdb_id is not None else season_number * 1000 + episode_number,
        first_aired=first_aired,
        watched=watched,
        last_watched_at=NOW if watched else None,
    )


def season(
    number: int,
    availability: str,
    watched: bool = False,
    *,
    episodes: tuple[TvEpisode, ...] | None = None,
) -> TvSeason:
    return TvSeason(
        season_number=number,
        availability=TvAvailability(availability, "PL", NOW),
        episodes=episodes if episodes is not None else (episode(number, 1, watched),),
    )


def show(
    *,
    seasons: tuple[TvSeason, ...],
    next_episode_season: int | None = None,
    tmdb_id: int = 303,
    imdb_id: str | None = "tt1234567",
    scrob_watchlist: bool = True,
    scrob_next_up: bool = False,
    lifecycle_state: str = "active",
    tvdb_id: int | None = 100,
    identity_status: str = "verified",
    any_regular_season_availability: str | None = None,
) -> TvShow:
    aggregate = any_regular_season_availability
    if aggregate is None:
        states = [value.availability.state for value in seasons]
        aggregate = (
            "available"
            if "available" in states
            else "confirmed_unavailable"
            if states and all(value == "confirmed_unavailable" for value in states)
            else "uncertain"
        )
    return TvShow(
        tmdb_id=tmdb_id,
        tvdb_id=tvdb_id,
        title="Example",
        availability=TvAvailability("unknown", "PL", None),
        seasons=seasons,
        next_episode_season=next_episode_season,
        imdb_id=imdb_id,
        scrob_watchlist=scrob_watchlist,
        scrob_next_up=scrob_next_up,
        lifecycle_state=lifecycle_state,
        identity_status=identity_status,
        any_regular_season_availability=aggregate,
    )


def collected(
    show_value: TvShow | None,
    *,
    sonarr_series: tuple[SonarrSeries, ...] = (),
    sonarr_episode_ids_by_tvdb: tuple[tuple[int, int, int, int], ...] = (),
    plex_watchlist: tuple[PlexTvShow, ...] = (),
    ownership: tuple[TvOwnership, ...] = (),
    errors: tuple[str, ...] = (),
    extra_shows: tuple[TvShow, ...] = (),
    plex_library: frozenset[object] = frozenset(),
) -> TvCollectedState:
    shows = extra_shows if show_value is None else (show_value, *extra_shows)
    return TvCollectedState(
        snapshot=TvSnapshot("3", "generation-1", NOW, NOW, "scheduled_full", True, shows),
        sonarr_series=sonarr_series,
        sonarr_episode_ids_by_tvdb=sonarr_episode_ids_by_tvdb,
        plex_watchlist=plex_watchlist,
        plex_library_identities=plex_library,
        ownership=ownership,
        collection_errors=errors,
    )


def test_unstarted_unavailable_show_selects_season_one_and_sonarr_add() -> None:
    plan = build_tv_plan(collected(show(seasons=(season(1, "confirmed_unavailable"),))))

    assert plan.selected_season_by_tvdb == {100: 1}
    assert [(decision.action, decision.action_id) for decision in plan.decisions_for("sonarr")] == [
        ("sonarr_add", "generation-1:sonarr:100:1:sonarr_add"),
        ("sonarr_monitor_season", "generation-1:sonarr:100:1:sonarr_monitor_season"),
        ("skip", "generation-1:sonarr:100:1:skip"),
    ]


def test_completed_first_season_selects_scrob_next_episode_season_only() -> None:
    plan = build_tv_plan(
        collected(
            show(
                seasons=(season(1, "available", watched=True), season(2, "confirmed_unavailable")),
                next_episode_season=2,
            )
        )
    )

    assert plan.selected_season_by_tvdb == {100: 2}


def test_existing_sonarr_series_is_adoption_candidate_not_auto_owned() -> None:
    existing = SonarrSeries(1, 100, "Example", False, {1: False}, {"id": 1, "tvdbId": 100})
    plan = build_tv_plan(collected(show(seasons=(season(1, "confirmed_unavailable"),)), sonarr_series=(existing,)))

    assert [decision.action for decision in plan.decisions_for("sonarr")] == [
        "sonarr_adoption_candidate"
    ]


def test_provider_unknown_blocks_sonarr_and_collection_error_blocks_applyable_plan() -> None:
    plan = build_tv_plan(
        collected(
            show(seasons=(season(1, "unknown"),)),
            errors=("plex_library: unavailable",),
        )
    )

    assert plan.applyable is False
    assert [(decision.action, decision.reason) for decision in plan.decisions_for("sonarr")] == [
        ("preserve", "sonarr_provider_availability_unknown")
    ]


def test_existing_real_plex_watchlist_show_keeps_desired_row_without_duplicate_add() -> None:
    existing = PlexTvShow("plex-show-100", VerifiedTvIdentity(100, None, None))

    plan = build_tv_plan(
        collected(
            show(seasons=(season(1, "available"),)),
            plex_watchlist=(existing,),
        )
    )

    decision = plan.decisions_for("plex_watchlist")[0]
    assert decision.action == "keep"
    assert (decision.tmdb_id, decision.imdb_id) == (303, "tt1234567")


def test_plex_add_carries_source_title_for_discovery_search() -> None:
    plan = build_tv_plan(collected(show(seasons=(season(1, "available"),))))

    decision = plan.decisions_for("plex_watchlist")[0]
    assert decision.action == "plex_add"
    assert decision.title == "Example"


def test_existing_real_plex_watchlist_show_is_removed_when_no_longer_desired() -> None:
    existing = PlexTvShow("plex-show-100", VerifiedTvIdentity(100, None, None))

    plan = build_tv_plan(
        collected(
            show(seasons=(season(1, "confirmed_unavailable"),)),
            plex_watchlist=(existing,),
        )
    )

    assert [decision.action for decision in plan.decisions_for("plex_watchlist")] == ["plex_remove"]


def test_selected_unavailable_season_skips_search_without_existing_sonarr_episode_ids() -> None:
    selected = season(
        1,
        "confirmed_unavailable",
        episodes=(
            episode(1, 1, watched=True, tvdb_id=1001),
            episode(1, 2, tvdb_id=1002),
            episode(1, 3, first_aired=NOW.replace(year=2027), tvdb_id=1003),
        ),
    )

    plan = build_tv_plan(collected(show(seasons=(selected,))))

    assert [(decision.action, decision.reason) for decision in plan.decisions_for("sonarr")] == [
        ("sonarr_add", "selected_season_confirmed_unavailable"),
        ("sonarr_monitor_season", "selected_season_confirmed_unavailable"),
        ("skip", "sonarr_episode_ids_unavailable"),
    ]


def test_completed_show_fallback_does_not_select_a_future_only_numbered_season() -> None:
    plan = build_tv_plan(
        collected(
            show(
                seasons=(
                    season(1, "available", watched=True),
                    season(
                        2,
                        "confirmed_unavailable",
                        episodes=(episode(2, 1, first_aired=NOW.replace(year=2027)),),
                    ),
                    season(3, "confirmed_unavailable"),
                )
            )
        )
    )

    assert plan.selected_season_by_tvdb == {}


def test_owned_unmonitored_sonarr_series_is_preserved_when_no_season_is_eligible() -> None:
    existing = SonarrSeries(1, 100, "Example", False, {1: True, 2: False}, {"id": 1, "tvdbId": 100})
    plan = build_tv_plan(
        collected(
            show(
                seasons=(
                    season(1, "available", watched=True),
                    season(
                        2,
                        "confirmed_unavailable",
                        episodes=(episode(2, 1, first_aired=NOW.replace(year=2027)),),
                    ),
                )
            ),
            sonarr_series=(existing,),
            ownership=(TvOwnership("sonarr", 100, "worker"),),
        )
    )

    assert [decision.action for decision in plan.decisions_for("sonarr")] == ["preserve"]


def test_selected_unavailable_season_searches_sonarr_internal_ids_not_tvdb_ids() -> None:
    existing = SonarrSeries(1, 100, "Example", True, {1: True}, {"id": 1, "tvdbId": 100})
    selected = season(
        1,
        "confirmed_unavailable",
        episodes=(episode(1, 1, tvdb_id=1001), episode(1, 2, tvdb_id=1002)),
    )
    plan = build_tv_plan(
        collected(
            show(seasons=(selected,)),
            sonarr_series=(existing,),
            sonarr_episode_ids_by_tvdb=((100, 1, 1, 9001), (100, 1, 2, 9002)),
            ownership=(TvOwnership("sonarr", 100, "worker"),),
        )
    )

    search = next(
        decision for decision in plan.decisions_for("sonarr") if decision.action == "sonarr_search_episodes"
    )
    assert search.episode_numbers == (9001, 9002)


def test_selected_unavailable_season_skips_search_when_sonarr_episode_ids_are_unavailable() -> None:
    existing = SonarrSeries(1, 100, "Example", True, {1: True}, {"id": 1, "tvdbId": 100})
    plan = build_tv_plan(
        collected(
            show(seasons=(season(1, "confirmed_unavailable"),)),
            sonarr_series=(existing,),
            ownership=(TvOwnership("sonarr", 100, "worker"),),
        )
    )

    decisions = plan.decisions_for("sonarr")
    assert "sonarr_search_episodes" not in [decision.action for decision in decisions]
    assert [(decision.action, decision.reason) for decision in decisions] == [
        ("skip", "sonarr_episode_ids_unavailable"),
    ]


def test_source_removed_show_removes_exact_plex_row_but_never_removes_sonarr() -> None:
    existing_plex = PlexTvShow("plex-show-100", VerifiedTvIdentity(100, 303, "tt1234567"))
    plan = build_tv_plan(
        collected(
            show(
                seasons=(season(1, "confirmed_unavailable"),),
                scrob_watchlist=False,
                lifecycle_state="source_removed",
            ),
            plex_watchlist=(existing_plex,),
        )
    )

    assert plan.selected_season_by_tvdb == {}
    assert [(decision.destination, decision.action, decision.reason) for decision in plan.decisions] == [
        ("plex_watchlist", "plex_remove", "plex_watchlist_not_desired"),
        ("sonarr", "skip", "source_removed_no_sonarr_mutation"),
    ]


def test_scrob_membership_drives_plex_formula_independently_of_lifecycle_hint() -> None:
    plan = build_tv_plan(
        collected(
            show(
                seasons=(season(1, "available"),),
                scrob_watchlist=True,
                lifecycle_state="caught_up",
            )
        )
    )

    assert [decision.action for decision in plan.decisions_for("plex_watchlist")] == [
        "plex_add"
    ]


@pytest.mark.parametrize("availability", ["unknown", "stale"])
def test_uncertain_provider_never_removes_existing_plex_watchlist(availability: str) -> None:
    existing = PlexTvShow("plex-show-100", VerifiedTvIdentity(100, 303, "tt1234567"))
    plan = build_tv_plan(collected(show(seasons=(season(1, availability),)), plex_watchlist=(existing,)))

    assert [(item.action, item.reason) for item in plan.decisions_for("plex_watchlist")] == [
        ("preserve", "plex_provider_availability_uncertain")
    ]


def test_nonverified_show_skips_while_verified_show_in_same_snapshot_is_planned() -> None:
    unresolved = show(
        seasons=(season(1, "confirmed_unavailable"),),
        tvdb_id=None,
        identity_status="missing",
    )
    verified = show(seasons=(season(1, "available"),), tvdb_id=200)
    plan = build_tv_plan(collected(verified, extra_shows=(unresolved,)))

    assert plan.selected_season_by_tvdb == {200: 1}
    assert any(item.tvdb_id is None and item.action == "preserve" for item in plan.decisions)
    assert any(item.tvdb_id == 200 and item.action == "plex_add" for item in plan.decisions)


def test_selected_season_mapping_cannot_be_mutated() -> None:
    plan = build_tv_plan(collected(show(seasons=(season(1, "available"),))))

    with pytest.raises(TypeError):
        plan.selected_season_by_tvdb[100] = 2


def test_no_snapshot_plan_has_an_immutable_empty_selected_season_mapping() -> None:
    plan = build_tv_plan(
        TvCollectedState(
            snapshot=None,
            sonarr_series=(),
            sonarr_episode_ids_by_tvdb=(),
            plex_watchlist=(),
            plex_library_identities=frozenset(),
            ownership=(),
            collection_errors=("backend_snapshot: unavailable",),
        )
    )

    assert plan.selected_season_by_tvdb == {}
    with pytest.raises(TypeError):
        plan.selected_season_by_tvdb[100] = 1


def test_nonverified_missing_tvdb_shows_have_distinct_stable_skip_action_ids() -> None:
    first = show(seasons=(season(1, "unknown"),), tvdb_id=None, identity_status="missing")
    second = TvShow(
        tmdb_id=11,
        tvdb_id=None,
        title="Other",
        availability=TvAvailability("unknown", "PL", None),
        seasons=(season(1, "unknown"),),
        identity_status="missing",
    )

    plan = build_tv_plan(collected(first, extra_shows=(second,)))

    assert len({decision.action_id for decision in plan.decisions}) == 4


@pytest.mark.parametrize(
    ("in_library", "in_source", "availability", "existing", "expected"),
    [
        (True, False, "confirmed_unavailable", False, "plex_add"),
        (True, False, "confirmed_unavailable", True, "keep"),
        (False, True, "available", False, "plex_add"),
        (False, True, "available", True, "keep"),
        (False, True, "confirmed_unavailable", False, "skip"),
        (False, True, "confirmed_unavailable", True, "plex_remove"),
        (False, True, "uncertain", False, "preserve"),
        (False, True, "uncertain", True, "preserve"),
        (False, False, "available", True, "plex_remove"),
    ],
)
def test_plex_formula_truth_table(
    in_library: bool,
    in_source: bool,
    availability: str,
    existing: bool,
    expected: str,
) -> None:
    identity = VerifiedTvIdentity(100, 303, "tt1234567")
    source_show = show(
        seasons=(season(1, availability if availability != "uncertain" else "unknown"),),
        scrob_watchlist=in_source,
        lifecycle_state="active" if in_source else "source_removed",
        any_regular_season_availability=availability,
    )
    library = (
        frozenset({LibraryShow("library-100", identity, "Library Exact")})
        if in_library
        else frozenset()
    )
    watchlist = (PlexTvShow("watchlist-100", identity),) if existing else ()

    plan = build_tv_plan(
        collected(source_show, plex_watchlist=watchlist, plex_library=library)
    )

    assert [item.action for item in plan.decisions_for("plex_watchlist") if item.tvdb_id == 100] == [
        expected
    ]


def test_scrob_next_up_alone_is_a_plex_source_candidate() -> None:
    candidate = show(
        seasons=(season(1, "available", watched=True), season(2, "available")),
        next_episode_season=2,
        scrob_watchlist=False,
        scrob_next_up=True,
        any_regular_season_availability="available",
    )

    plan = build_tv_plan(collected(candidate))

    assert [item.action for item in plan.decisions_for("plex_watchlist")] == ["plex_add"]


def test_unstarted_next_up_only_show_selects_its_next_up_season_for_sonarr() -> None:
    candidate = show(
        seasons=(season(1, "available"), season(2, "confirmed_unavailable")),
        next_episode_season=2,
        scrob_watchlist=False,
        scrob_next_up=True,
    )

    plan = build_tv_plan(collected(candidate))

    assert plan.selected_season_by_tvdb == {100: 2}
    assert "sonarr_add" in [item.action for item in plan.decisions_for("sonarr")]


def test_library_only_show_absent_from_backend_adds_by_exact_identity_and_library_title() -> None:
    library = LibraryShow(
        "library-812",
        VerifiedTvIdentity(812, 1812, "tt0001812"),
        "Exact Library Title",
    )

    plan = build_tv_plan(collected(None, plex_library=frozenset({library})))

    decision = plan.decisions_for("plex_watchlist")[0]
    assert (decision.action, decision.tvdb_id, decision.title) == (
        "plex_add",
        812,
        "Exact Library Title",
    )


def test_library_only_add_without_trustworthy_title_fails_closed() -> None:
    library = LibraryShow(
        "library-812",
        VerifiedTvIdentity(812, 1812, "tt0001812"),
        None,
    )

    plan = build_tv_plan(collected(None, plex_library=frozenset({library})))

    decision = plan.decisions_for("plex_watchlist")[0]
    assert (decision.action, decision.reason, decision.title) == (
        "preserve",
        "plex_library_title_unavailable",
        None,
    )


def test_any_season_availability_drives_plex_without_changing_sonarr_selection() -> None:
    source_show = show(
        seasons=(season(1, "confirmed_unavailable"), season(2, "available")),
        any_regular_season_availability="available",
    )

    plan = build_tv_plan(collected(source_show))

    assert plan.selected_season_by_tvdb == {100: 1}
    assert "sonarr_add" in [item.action for item in plan.decisions_for("sonarr")]
    assert [item.action for item in plan.decisions_for("plex_watchlist")] == ["plex_add"]


def test_scrob_next_up_season_and_completed_fallback_are_independent_of_plex_availability() -> None:
    next_up = show(
        seasons=(season(1, "available", watched=True), season(2, "confirmed_unavailable")),
        next_episode_season=2,
        scrob_watchlist=False,
        scrob_next_up=True,
        any_regular_season_availability="available",
    )
    fallback = show(
        seasons=(season(1, "available", watched=True), season(2, "confirmed_unavailable")),
        scrob_watchlist=False,
        scrob_next_up=False,
        lifecycle_state="active",
        tvdb_id=200,
        tmdb_id=403,
        any_regular_season_availability="available",
    )

    plan = build_tv_plan(collected(next_up, extra_shows=(fallback,)))

    assert plan.selected_season_by_tvdb == {100: 2, 200: 2}


def test_conflicting_backend_and_live_plex_identity_preserves_row() -> None:
    live = PlexTvShow(
        "watchlist-100",
        VerifiedTvIdentity(100, 999, "tt1234567"),
    )
    source_show = show(
        seasons=(season(1, "available"),),
        any_regular_season_availability="available",
    )

    plan = build_tv_plan(collected(source_show, plex_watchlist=(live,)))

    assert [(item.action, item.reason) for item in plan.decisions_for("plex_watchlist")] == [
        ("preserve", "plex_identity_conflict")
    ]


def test_plex_mutation_difference_orders_additions_before_removals_then_tvdb() -> None:
    add_high = show(seasons=(season(1, "available"),), tvdb_id=300, tmdb_id=1300)
    add_low = show(seasons=(season(1, "available"),), tvdb_id=200, tmdb_id=1200)
    remove_high = PlexTvShow("watchlist-500", VerifiedTvIdentity(500, None, None))
    remove_low = PlexTvShow("watchlist-400", VerifiedTvIdentity(400, None, None))

    plan = build_tv_plan(
        collected(
            add_high,
            extra_shows=(add_low,),
            plex_watchlist=(remove_high, remove_low),
        )
    )

    mutations = [
        (item.action, item.tvdb_id)
        for item in plan.decisions_for("plex_watchlist")
        if item.action in {"plex_add", "plex_remove"}
    ]
    assert mutations == [
        ("plex_add", 200),
        ("plex_add", 300),
        ("plex_remove", 400),
        ("plex_remove", 500),
    ]


def test_opaque_plex_preserve_ids_are_stable_across_collection_order() -> None:
    first = PlexTvShow("opaque-b", None, identity_status="missing")
    second = PlexTvShow("opaque-a", None, identity_status="conflict")
    source_show = show(seasons=(season(1, "available"),))

    forward = build_tv_plan(
        collected(source_show, plex_watchlist=(first, second))
    )
    reverse = build_tv_plan(
        collected(source_show, plex_watchlist=(second, first))
    )

    assert [item.action_id for item in forward.decisions] == [
        item.action_id for item in reverse.decisions
    ]


def test_unidentified_live_watchlist_row_blocks_new_add_to_avoid_duplicate() -> None:
    opaque = PlexTvShow("opaque-current", None, identity_status="missing")
    source_show = show(seasons=(season(1, "available"),))

    plan = build_tv_plan(collected(source_show, plex_watchlist=(opaque,)))

    exact = next(item for item in plan.decisions if item.tvdb_id == 100)
    assert (exact.action, exact.reason) == (
        "preserve",
        "plex_current_identity_unresolved",
    )
    assert not any(item.action == "plex_add" for item in plan.decisions)


def test_missing_backend_identity_blocks_unrelated_exact_live_row_removal() -> None:
    unresolved = show(
        seasons=(season(1, "available"),),
        tvdb_id=None,
        identity_status="missing",
    )
    exact_live = PlexTvShow("watchlist-900", VerifiedTvIdentity(900, None, None))

    plan = build_tv_plan(collected(unresolved, plex_watchlist=(exact_live,)))

    exact_decision = next(item for item in plan.decisions if item.tvdb_id == 900)
    assert (exact_decision.action, exact_decision.reason) == (
        "preserve",
        "plex_desired_identity_unresolved",
    )


def test_unidentified_library_row_blocks_exact_live_row_removal() -> None:
    unresolved_library = PlexTvShow(
        "library-opaque",
        None,
        title="Private Library Title",
        identity_status="missing",
    )
    exact_live = PlexTvShow("watchlist-900", VerifiedTvIdentity(900, None, None))

    plan = build_tv_plan(
        collected(
            None,
            plex_watchlist=(exact_live,),
            plex_library=frozenset({unresolved_library}),
        )
    )

    exact_decision = next(item for item in plan.decisions if item.tvdb_id == 900)
    assert (exact_decision.action, exact_decision.reason) == (
        "preserve",
        "plex_desired_identity_unresolved",
    )


def test_planner_emits_complete_truth_table_and_opaque_supervision_evidence() -> None:
    exact_identity = VerifiedTvIdentity(100, 303, "tt1234567")
    exact_live = PlexTvShow("watchlist-100", exact_identity)
    opaque_live = PlexTvShow("opaque-live", None, identity_status="missing")
    library_only = LibraryShow(
        "library-812",
        VerifiedTvIdentity(812, 1812, "tt0001812"),
        "Private Library Title",
    )
    source_show = show(
        seasons=(season(1, "available"),),
        scrob_watchlist=True,
        scrob_next_up=False,
        any_regular_season_availability="available",
    )

    plan = build_tv_plan(
        collected(
            source_show,
            plex_watchlist=(exact_live, opaque_live),
            plex_library=frozenset({library_only}),
        )
    )

    sonarr = next(item for item in plan.decisions_for("sonarr") if item.tvdb_id == 100)
    assert (sonarr.action, sonarr.reason) == (
        "skip",
        "selected_season_available_no_sonarr_mutation",
    )
    exact = next(
        item
        for item in plan.decisions_for("plex_watchlist")
        if item.tvdb_id == 100
    )
    assert (
        exact.identity_outcome,
        exact.plex_library_present,
        exact.scrob_watchlist,
        exact.scrob_next_up,
        exact.plex_watchlist_present,
        exact.any_regular_season_availability,
        exact.selected_season_number,
        exact.selected_season_availability,
    ) == ("verified", False, True, False, True, "available", 1, "available")

    library = next(
        item
        for item in plan.decisions_for("plex_watchlist")
        if item.tvdb_id == 812
    )
    assert (
        library.identity_outcome,
        library.plex_library_present,
        library.scrob_watchlist,
        library.scrob_next_up,
        library.plex_watchlist_present,
        library.any_regular_season_availability,
        library.selected_season_availability,
    ) == ("verified", True, False, False, False, "not_applicable", "not_selected")

    opaque = next(item for item in plan.decisions if item.tvdb_id is None)
    assert (
        opaque.action,
        opaque.identity_outcome,
        opaque.plex_watchlist_present,
        opaque.plex_library_present,
    ) == ("preserve", "missing", False, False)
