from __future__ import annotations

import sys
from pathlib import Path

import pytest

VOD_FILTER_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(VOD_FILTER_ROOT))

from src.clients.plex_tv_client import PlexTvClient, PlexTvShow, VerifiedTvIdentity


class Guid:
    def __init__(self, value: str):
        self.id = value


class Item:
    def __init__(self, item_type: str, key: str, guids: list[str], title: str | None = "Example"):
        self.type = item_type
        self.ratingKey = key
        self.guids = [Guid(guid) for guid in guids]
        self.title = title
        self.added = False
        self.removed = False

    def addToWatchlist(self) -> None:
        self.added = True

    def removeFromWatchlist(self) -> None:
        self.removed = True


class Library:
    def __init__(self, items: list[Item]):
        self.items = items
        self.requested_name: str | None = None

    def section(self, name: str):
        self.requested_name = name
        return self

    def all(self):
        return self.items


class Server:
    def __init__(self, library_items: list[Item]):
        self.library = Library(library_items)


class Account:
    def __init__(self, watchlist: list[Item], discovery: list[Item]):
        self._watchlist = watchlist
        self._discovery = discovery
        self.discovery_queries: list[dict] = []

    def watchlist(self, **kwargs):
        assert kwargs == {"libtype": "show"}
        return self._watchlist

    def searchDiscover(self, **kwargs):
        self.discovery_queries.append(kwargs)
        return self._discovery


class ReusedTargetAccount(Account):
    def __init__(self, initial_watchlist: list[Item], replacement: Item):
        super().__init__(initial_watchlist, [])
        self.replacement = replacement
        self.watchlist_calls = 0

    def watchlist(self, **kwargs):
        self.watchlist_calls += 1
        if self.watchlist_calls == 1:
            return super().watchlist(**kwargs)
        return [self.replacement]


def client(account: Account, library_items: list[Item] = []) -> PlexTvClient:
    return PlexTvClient.from_objects(account=account, server=Server(library_items))


def test_watchlist_preserves_unverified_rows_and_library_exposes_exact_title() -> None:
    show = Item("show", "show-1", ["tvdb://123", "tmdb://9", "imdb://tt0000009"])
    movie = Item("movie", "movie-1", ["tvdb://123"])
    missing_tvdb = Item("show", "show-2", ["tmdb://9"])
    account = Account([show, movie, missing_tvdb], [])
    plex = client(account, [show, movie, missing_tvdb])

    watchlist = plex.get_watchlist_shows()
    assert len(watchlist) == 2
    assert watchlist[0] == PlexTvShow(
        target_id="show-1",
        identity=VerifiedTvIdentity(123, 9, "tt0000009"),
    )
    assert watchlist[1].identity is None
    assert watchlist[1].identity_status == "missing"
    assert plex.get_library_show_identities("TV") == {
        VerifiedTvIdentity(123, 9, "tt0000009")
    }
    assert hasattr(plex, "get_library_shows")
    library = plex.get_library_shows("TV")
    assert library[0].identity == VerifiedTvIdentity(123, 9, "tt0000009")
    assert library[0].title == "Example"
    assert library[1].identity is None
    assert library[1].identity_status == "missing"


def test_duplicate_live_tvdb_rows_are_collected_as_ambiguous_preserves() -> None:
    first = Item("show", "show-1", ["tvdb://123", "tmdb://9"])
    second = Item("show", "show-2", ["tvdb://123", "tmdb://9"])

    rows = client(Account([first, second], [])).get_watchlist_shows()

    assert len(rows) == 2
    assert {row.identity_status for row in rows} == {"ambiguous"}


def test_unidentified_target_keys_are_stable_across_live_collection_order() -> None:
    missing = Item("show", "", ["tmdb://9"])
    conflict = Item("show", "", ["tvdb://invalid"])

    forward = client(Account([missing, conflict], [])).get_watchlist_shows()
    reverse = client(Account([conflict, missing], [])).get_watchlist_shows()

    assert {
        row.identity_status: row.target_id for row in forward
    } == {
        row.identity_status: row.target_id for row in reverse
    }


def test_add_and_remove_authorize_only_an_exact_tvdb_guid() -> None:
    wrong = Item("show", "wrong", ["tvdb://999", "tmdb://9"])
    exact = Item("show", "exact", ["tvdb://123", "tmdb://9"])
    account = Account([], [wrong, exact])
    plex = client(account)
    identity = VerifiedTvIdentity(123, 9, None)

    assert plex.add_watchlist_show(identity, "Exact Show") is True
    assert wrong.added is False
    assert exact.added is True
    assert account.discovery_queries == [{"query": "Exact Show", "limit": 50, "libtype": "show"}]

    account._watchlist = [wrong, exact]
    assert plex.remove_watchlist_show(tvdb_id=123, tmdb_id=9, imdb_id=None) is True
    assert wrong.removed is False
    assert exact.removed is True


@pytest.mark.parametrize(
    "conflicting_guids",
    [
        ["tvdb://123", "tmdb://999", "imdb://tt0000009"],
        ["tvdb://123", "tmdb://9", "imdb://tt0000999"],
    ],
)
def test_watchlist_add_and_remove_quarantine_conflicting_known_guid_identifiers(
    conflicting_guids: list[str],
) -> None:
    conflicting = Item("show", "conflicting", conflicting_guids)
    identity = VerifiedTvIdentity(123, 9, "tt0000009")

    add_account = Account([], [conflicting])
    assert client(add_account).add_watchlist_show(identity, "Conflicting Show") is False
    assert conflicting.added is False

    remove_account = Account([conflicting], [])
    assert client(remove_account).remove_watchlist_show(123, 9, "tt0000009") is False
    assert conflicting.removed is False


def test_watchlist_remove_rejects_a_noncanonical_alternate_guid() -> None:
    tmdb_only = Item("show", "show-1", ["tmdb://9"])

    removed = client(Account([tmdb_only], [])).remove_watchlist_show(
        tvdb_id=123,
        tmdb_id=9,
        imdb_id=None,
    )

    assert removed is False
    assert tmdb_only.removed is False


@pytest.mark.parametrize(
    "replacement",
    [
        Item("movie", "reused-key", ["tvdb://123", "tmdb://9"]),
        Item("show", "reused-key", ["tmdb://9"]),
        Item("show", "reused-key", ["tvdb://999", "tmdb://9"]),
    ],
)
def test_watchlist_remove_revalidates_reused_target_id_before_mutation(replacement: Item) -> None:
    initial = Item("show", "reused-key", ["tvdb://123", "tmdb://9"])
    account = ReusedTargetAccount([initial], replacement)

    removed = client(account).remove_watchlist_show(
        tvdb_id=123,
        tmdb_id=9,
        imdb_id=None,
    )

    assert removed is False
    assert replacement.removed is False


def test_plex_tv_client_has_no_library_write_surface() -> None:
    forbidden = {"delete_from_library", "delete_episode", "remove_library_item"}

    assert forbidden.isdisjoint(dir(PlexTvClient))
