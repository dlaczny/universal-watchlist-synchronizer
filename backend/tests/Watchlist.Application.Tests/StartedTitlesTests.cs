using FluentAssertions;
using Watchlist.Application;

namespace Watchlist.Application.Tests;

public sealed class StartedTitlesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Choose_ReturnsWhatWasStoppedInTheMiddle_LastPlayedFirst()
    {
        Library library = new();
        library.Movies.Add((1, Stopped(3)));
        library.Movies.Add((2, Finished(1)));
        library.Movies.Add((3, Stopped(200)));
        library.Episodes.Add((new(5, 1, 2), Stopped(2)));

        StartedTitles.Choose(library.Build(), Now).Should().Equal(
            new StartedTitle("tv", 5, 1, 2, "Title", Now.AddDays(-2), 10, 100),
            new StartedTitle("movie", 1, null, null, null, Now.AddDays(-3), 10, 100));
    }

    [Fact]
    public void Choose_LooksOnlyAtTheLastPlayOfATitle()
    {
        Library library = new();
        library.Movies.Add((1, Stopped(3)));
        library.Movies.Add((1, Finished(2)));
        library.Episodes.Add((new(5, 1, 2), Stopped(4)));
        library.Episodes.Add((new(5, 1, 3), Finished(1)));
        library.Episodes.Add((new(6, 1, 1), Stopped(4)));
        library.Episodes.Add((new(6, 1, 2), Stopped(1)));

        StartedTitles.Choose(library.Build(), Now).Should().ContainSingle()
            .Which.Should().Match<StartedTitle>(title => title.TmdbId == 6 && title.EpisodeNumber == 2);
    }

    private static PlaybackItem Stopped(int daysAgo) =>
        new(null, Now.AddDays(-daysAgo), false, true) { Stop = new PlaybackStop("Title", 10, 100) };

    private static PlaybackItem Finished(int daysAgo) => new(null, Now.AddDays(-daysAgo), true, false);

    private sealed class Library
    {
        public List<(int TmdbId, PlaybackItem Item)> Movies { get; } = [];

        public List<(LibraryEpisode Episode, PlaybackItem Item)> Episodes { get; } = [];

        public PlaybackLibrary Build() => new(
            Movies.ToLookup(entry => entry.TmdbId, entry => entry.Item),
            Episodes.ToLookup(entry => entry.Episode, entry => entry.Item));
    }
}
