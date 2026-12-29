using System.Runtime.CompilerServices;
using FluentAssertions;
using Watchlist.Application;
using Watchlist.Domain;

namespace Watchlist.Application.Tests;

public sealed class VodPlayRecognizerTests
{
    private static readonly VodShow HighPotential = new(
        226637,
        ["Genialna Morgan", "High Potential"],
        [Episode(1, 1, "Pilot", 45), Episode(1, 2, "Taniec z gwiazdami", 43)]);

    private static readonly VodShow RickAndMorty = new(
        60625,
        ["Rick i Morty", "Rick and Morty"],
        [new VodEpisode(9, 10, ["Pole snów", "Field of Dreams"], 22, [])]);

    private static readonly VodShow OnePiece = new(
        37854,
        ["One Piece"],
        [Episode(6, 5, "Legendarna rodzina! Kłamca Noland.", 24), Episode(6, 148, "Legendarna rodzina! Kłamca Noland.", 24)]);

    private static readonly VodShow MobLand = new(
        247718,
        ["Strefa gangsterów", "MobLand"],
        [new VodEpisode(2, 10, ["Śmierć królowej", "The Queen is Dead"], 47, []), Episode(2, 4, "Odcinek 4", 44)]);

    private static readonly VodShow GenialnaM = new(320933, ["Genialna M."], [Episode(1, 4, "Odcinek 4", 44)]);

    private static readonly VodShow Fallout = new(
        106379,
        ["Fallout"],
        [new VodEpisode(2, 8, ["Strip"], 56, ["https://app.primevideo.com/detail?gti=amzn1.dv.gti.a2219c1a"])]);

    private static readonly VodMovie Drought = new(
        585083,
        ["Susza", "The Dry"],
        117,
        ["https://app.primevideo.com/detail?gti=amzn1.dv.gti.dry"]);

    [Fact]
    public async Task Disney_ReadsTheNumbers()
    {
        VodPlay play = await Recognize(
            Report(VodPlayRecognizer.DisneyPlus, "Genialna Morgan", subtitle: "S1:O1 Pilot", duration: 2715));

        play.Status.Should().Be(VodPlayStatus.Certain);
        ShouldBeEpisode(play, 226637, 1, 1);
    }

    [Fact]
    public async Task Disney_WithoutNumbers_IsAMovie()
    {
        VodPlay play = await Recognize(Report(VodPlayRecognizer.DisneyPlus, "Susza", duration: 117 * 60));

        play.Status.Should().Be(VodPlayStatus.Certain);
        play.Matches.Should().ContainSingle().Which.Should().Match<VodMatch>(match => !match.IsSeries && match.TmdbId == 585083);
    }

    [Fact]
    public async Task HboMax_FindsTheEpisodeByItsEnglishTitle()
    {
        VodPlay play = await Recognize(Report(
            VodPlayRecognizer.HboMax, "Field of Dreams", "Field of Dreams", "Rick and Morty", duration: 1369));

        play.Status.Should().Be(VodPlayStatus.Certain);
        ShouldBeEpisode(play, 60625, 9, 10);
    }

    [Fact]
    public async Task Crunchyroll_ListedTwice_IsNotCertainWithoutKnownNumbers()
    {
        VodPlay play = await Recognize(Report(
            VodPlayRecognizer.Crunchyroll, "One Piece", "Legendarna rodzina! Kłamca Noland.", duration: 1415));

        play.Status.Should().Be(VodPlayStatus.Uncertain);
        play.Matches.Should().HaveCount(2);
    }

    [Fact]
    public async Task SkyShowtime_FindsAUniqueEpisodeTitle()
    {
        VodPlay play = await Recognize(Report(
            VodPlayRecognizer.SkyShowtime, "The Queen Is Dead", "The Queen Is Dead", duration: 2768));

        play.Status.Should().Be(VodPlayStatus.Certain);
        ShouldBeEpisode(play, 247718, 2, 10);
    }

    [Theory]
    [InlineData("Odcinek 4", 2)]
    [InlineData("Odcinek 5", 0)]
    public async Task SkyShowtime_GenericEpisodeTitle_IsNeverCertain(string title, int matches)
    {
        VodPlay play = await Recognize(Report(VodPlayRecognizer.SkyShowtime, title, title, duration: 44 * 60));

        play.Status.Should().Be(matches == 0 ? VodPlayStatus.Unknown : VodPlayStatus.Uncertain);
        play.Matches.Should().HaveCount(matches);
    }

    [Fact]
    public async Task SkyShowtime_OneGenericEpisodeLeft_IsStillUncertain()
    {
        VodPlay play = await Recognize(
            Report(VodPlayRecognizer.SkyShowtime, "Odcinek 4", "Odcinek 4", duration: 44 * 60),
            new FakeCatalog([GenialnaM], []));

        play.Status.Should().Be(VodPlayStatus.Uncertain);
        ShouldBeEpisode(play, 320933, 1, 4);
    }

    [Theory]
    [InlineData(55 * 60, VodPlayStatus.Certain)]
    [InlineData(20 * 60, VodPlayStatus.Unfinished)]
    public async Task PrimeVideo_UsesTheIdAndTheCatalogLength(int position, VodPlayStatus status)
    {
        VodPlay play = await Recognize(Report(
            VodPlayRecognizer.PrimeVideo, null, mediaId: "amzn1.dv.gti.a2219c1a", position: position));

        play.Status.Should().Be(status);
        ShouldBeEpisode(play, 106379, 2, 8);
    }

    [Fact]
    public async Task PrimeVideo_FindsMovies()
    {
        VodPlay play = await Recognize(Report(
            VodPlayRecognizer.PrimeVideo, null, mediaId: "amzn1.dv.gti.dry", position: 115 * 60));

        play.Status.Should().Be(VodPlayStatus.Certain);
        play.Matches.Should().ContainSingle().Which.TmdbId.Should().Be(585083);
    }

    [Fact]
    public async Task OtherLength_IsNotCertain()
    {
        VodPlay play = await Recognize(Report(VodPlayRecognizer.DisneyPlus, "Susza", duration: 50 * 60));

        play.Status.Should().Be(VodPlayStatus.Uncertain);
    }

    [Fact]
    public async Task UnknownTitle_IsUnknown()
    {
        VodPlay play = await Recognize(Report(VodPlayRecognizer.HboMax, "Nothing", "Nothing", "Nobody", duration: 1000));

        play.Status.Should().Be(VodPlayStatus.Unknown);
    }

    private static Task<VodPlay> Recognize(VodPlayReport report, FakeCatalog? catalog = null)
    {
        return new VodPlayRecognizer(
            catalog ?? new FakeCatalog(
                [HighPotential, RickAndMorty, OnePiece, MobLand, GenialnaM, Fallout],
                [Drought]),
            new NoShows()).RecognizeAsync(report, CancellationToken.None);
    }

    private static void ShouldBeEpisode(VodPlay play, int tmdbId, int season, int number)
    {
        VodMatch match = play.Matches.Should().ContainSingle().Subject;
        (match.IsSeries, match.TmdbId, match.SeasonNumber, match.EpisodeNumber)
            .Should().Be((true, tmdbId, season, number));
    }

    private static VodPlayReport Report(
        string app,
        string? title,
        string? displayTitle = null,
        string? subtitle = null,
        string? mediaId = null,
        int? duration = null,
        int? position = null)
    {
        return new VodPlayReport(
            Guid.NewGuid(),
            app,
            title,
            displayTitle,
            subtitle,
            mediaId,
            null,
            duration,
            position ?? duration ?? 0,
            60,
            DateTimeOffset.UnixEpoch);
    }

    private static VodEpisode Episode(int season, int number, string title, int runtime)
    {
        return new VodEpisode(season, number, [title], runtime, []);
    }

    private sealed class NoShows : ITvShowReadRepository
    {
        public Task<PublishedTvGeneration?> GetPublishedAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<PublishedTvGeneration?>(null);
        }

        public Task<TvShow?> GetPublishedShowAsync(string id, CancellationToken cancellationToken)
        {
            return Task.FromResult<TvShow?>(null);
        }
    }

    private sealed class FakeCatalog(IReadOnlyList<VodShow> shows, IReadOnlyList<VodMovie> movies) : IVodCatalog
    {
        public Task<IReadOnlyList<VodShow>> FindShowsAsync(string title, CancellationToken cancellationToken)
        {
            return Task.FromResult(shows);
        }

        public Task<IReadOnlyList<VodMovie>> FindMoviesAsync(string title, CancellationToken cancellationToken)
        {
            return Task.FromResult(movies);
        }

        public Task<IReadOnlyList<VodShowReference>> GetServiceShowsAsync(
            int providerId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<VodShowReference>>(
                shows.Select((show, index) => new VodShowReference($"{index}", show.TmdbId)).ToArray());
        }

        public Task<VodShow?> GetShowAsync(string id, CancellationToken cancellationToken)
        {
            return Task.FromResult<VodShow?>(shows[int.Parse(id)]);
        }

        public async IAsyncEnumerable<VodMovie> GetServiceMoviesAsync(
            int providerId,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            foreach (VodMovie movie in movies)
            {
                yield return movie;
            }
        }
    }
}
