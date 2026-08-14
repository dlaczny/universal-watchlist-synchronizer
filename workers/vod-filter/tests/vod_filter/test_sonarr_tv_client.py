from __future__ import annotations

import json
import sys
from pathlib import Path

import httpx
import pytest


VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.clients.sonarr_tv_client import SonarrTvClient, SonarrTvError, SonarrSeries


def sonarr_client(handler) -> SonarrTvClient:
    return SonarrTvClient(
        "http://sonarr.local",
        "test-key",
        http_client=httpx.Client(transport=httpx.MockTransport(handler)),
    )


def series_payload(series_id: int = 44, tvdb_id: int = 123) -> dict:
    return {
        "id": series_id,
        "tvdbId": tvdb_id,
        "title": "Exact Show",
        "monitored": False,
        "monitorNewItems": "none",
        "seasons": [
            {"seasonNumber": 0, "monitored": False},
            {"seasonNumber": 1, "monitored": False},
        ],
    }


def episode_payload(
    internal_id: int,
    season_number: int,
    episode_number: int,
    *,
    series_id: int = 44,
) -> dict:
    return {
        "id": internal_id,
        "seriesId": series_id,
        "seasonNumber": season_number,
        "episodeNumber": episode_number,
    }


def test_lookup_uses_tvdb_term_and_rejects_mismatched_result() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        assert request.method == "GET"
        assert request.url.path == "/api/v3/series/lookup"
        assert request.url.params == httpx.QueryParams({"term": "tvdb:123"})
        return httpx.Response(200, json=[series_payload(tvdb_id=999)])

    with pytest.raises(SonarrTvError, match="TVDB identity mismatch"):
        sonarr_client(handler).lookup_by_tvdb(123)


def test_get_series_by_tvdb_reads_the_list_and_matches_only_exact_identity() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        assert request.method == "GET"
        assert request.url.path == "/api/v3/series"
        return httpx.Response(200, json=[series_payload(10, 999), series_payload(11, 123)])

    result = sonarr_client(handler).get_series_by_tvdb(123)

    assert result == SonarrSeries(
        series_id=11,
        tvdb_id=123,
        title="Exact Show",
        monitored=False,
        seasons={0: False, 1: False},
        resource=series_payload(11, 123),
    )


def test_get_all_series_rejects_duplicate_internal_series_ids_across_tvdb_parents() -> None:
    payload = [series_payload(44, 123), series_payload(44, 456)]

    with pytest.raises(SonarrTvError, match="duplicate internal series ID"):
        sonarr_client(lambda _request: httpx.Response(200, json=payload)).get_all_series()


def test_episode_lookup_maps_requested_positions_after_exact_parent_tvdb_proof() -> None:
    series = SonarrSeries(44, 123, "Exact Show", True, {1: True, 2: True}, series_payload())
    requests: list[httpx.QueryParams] = []

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request.url.params)
        season = int(request.url.params["seasonNumber"])
        if season == 1:
            return httpx.Response(
                200,
                json=[episode_payload(9001, 1, 1), episode_payload(9002, 1, 2)],
            )
        return httpx.Response(200, json=[episode_payload(9003, 2, 1)])

    result = sonarr_client(handler).get_episode_ids_by_tvdb(
        series,
        ((2, 1), (1, 2), (1, 1)),
    )

    assert result == {(1, 1): 9001, (1, 2): 9002, (2, 1): 9003}
    assert requests == [
        httpx.QueryParams({"seriesId": "44", "seasonNumber": "1"}),
        httpx.QueryParams({"seriesId": "44", "seasonNumber": "2"}),
    ]


@pytest.mark.parametrize(
    ("requested", "payload", "reason"),
    [
        (((1, 1), (1, 2)), [episode_payload(9001, 1, 1)], "incomplete"),
        (((1, 1),), [episode_payload(9001, 1, 1), episode_payload(9002, 1, 1)], "duplicate position"),
        (((1, 1),), [episode_payload(9001, 1, 1, series_id=45)], "series identity mismatch"),
        (((1, 1),), [{"id": 9001, "seasonNumber": 1, "episodeNumber": 1}], "series ID"),
        (((1, 1),), [episode_payload(9001, 0, 1)], "regular season"),
        (((1, 1),), [episode_payload(0, 1, 1)], "episode ID"),
        (((1, 1),), [None], "episode row"),
    ],
)
def test_episode_lookup_rejects_ambiguous_or_incomplete_position_mapping(
    requested, payload, reason: str
) -> None:
    series = SonarrSeries(44, 123, "Exact Show", True, {1: True}, series_payload())

    with pytest.raises(SonarrTvError, match=reason):
        sonarr_client(lambda _request: httpx.Response(200, json=payload)).get_episode_ids_by_tvdb(
            series,
            requested,
        )


@pytest.mark.parametrize("requested", [(), ((0, 1),), ((1, 0),), ((1, 1), (1, 1))])
def test_episode_lookup_rejects_invalid_requested_position_contract(requested) -> None:
    series = SonarrSeries(44, 123, "Exact Show", True, {1: True}, series_payload())

    with pytest.raises(SonarrTvError, match="requested episode positions"):
        sonarr_client(lambda _request: pytest.fail("must not call Sonarr")).get_episode_ids_by_tvdb(
            series,
            requested,
        )


def test_episode_lookup_rejects_parent_series_resource_without_exact_positive_tvdb() -> None:
    series = SonarrSeries(
        44,
        123,
        "Private title",
        True,
        {1: True},
        {"id": 44, "title": "Private title"},
    )

    with pytest.raises(SonarrTvError) as raised:
        sonarr_client(lambda _request: pytest.fail("must not call Sonarr")).get_episode_ids_by_tvdb(
            series,
            ((1, 1),),
        )

    assert "Private title" not in str(raised.value)


def test_sonarr_errors_do_not_retain_credentials_or_raw_payload_in_exception_chain() -> None:
    series = SonarrSeries(44, 123, "Private title", True, {1: True}, series_payload())
    client = sonarr_client(
        lambda _request: httpx.Response(200, content=b"Private title test-key raw-payload")
    )

    with pytest.raises(SonarrTvError) as raised:
        client.get_episode_ids_by_tvdb(series, ((1, 1),))

    assert "Private title" not in str(raised.value)
    assert "test-key" not in str(raised.value)
    assert "raw-payload" not in str(raised.value)
    assert raised.value.__cause__ is None


def test_add_series_posts_only_an_exact_tvdb_lookup_result() -> None:
    requests: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        if request.method == "GET":
            return httpx.Response(200, json=[series_payload(tvdb_id=123)])
        body = json.loads(request.content)
        assert body["rootFolderPath"] == "/tv"
        assert body["qualityProfileId"] == 7
        return httpx.Response(201, json=series_payload(55, 123))

    lookup = sonarr_client(handler).lookup_by_tvdb(123)
    added = sonarr_client(handler).add_series(lookup, "/tv", 7)

    assert added.series_id == 55
    assert [request.url.path for request in requests] == [
        "/api/v3/series/lookup",
        "/api/v3/series",
    ]


def test_monitoring_updates_preserve_exact_series_identity_and_other_seasons() -> None:
    requests: list[httpx.Request] = []
    series = SonarrSeries(
        44,
        123,
        "Exact Show",
        False,
        {0: False, 1: False, 2: False},
        {
            **series_payload(44, 123),
            "seasons": [
                {"seasonNumber": 0, "monitored": False},
                {"seasonNumber": 1, "monitored": False},
                {"seasonNumber": 2, "monitored": False},
            ],
        },
    )

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        body = json.loads(request.content)
        if len(requests) == 1:
            assert [season["monitored"] for season in body["seasons"]] == [False, False, False]
        else:
            assert [season["monitored"] for season in body["seasons"]] == [False, True, False]
        return httpx.Response(202, json=body)

    client = sonarr_client(handler)
    monitored = client.set_series_monitored(series, True)
    season_monitored = client.set_season_monitored(monitored, 1)

    assert monitored.monitored is True
    assert season_monitored.seasons == {0: False, 1: True, 2: False}


def test_search_episode_ids_sends_only_unique_positive_episode_ids() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        assert json.loads(request.content) == {"name": "EpisodeSearch", "episodeIds": [3, 4]}
        return httpx.Response(201, json={"id": 89})

    sonarr_client(handler).search_episode_ids(44, [4, 3, 4])


def test_sonarr_client_has_no_delete_surface() -> None:
    assert {"delete_series", "delete_episode_file", "remove_series"}.isdisjoint(
        dir(SonarrTvClient)
    )
