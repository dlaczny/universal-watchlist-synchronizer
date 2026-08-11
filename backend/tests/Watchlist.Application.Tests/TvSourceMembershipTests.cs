using FluentAssertions;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class TvSourceMembershipTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void IsPresent_UsesScrobWatchlistOrNextUp(
        bool scrobWatchlist,
        bool scrobNextUp,
        bool expected)
    {
        TvSourceMembership membership = new(scrobWatchlist, scrobNextUp);

        membership.IsPresent.Should().Be(expected);
    }
}
