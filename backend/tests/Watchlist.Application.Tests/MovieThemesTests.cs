using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class MovieThemesTests
{
    [Theory]
    [InlineData("Science Fiction,Drama", "dystopia", 130, "dark_scifi")]
    [InlineData("Science Fiction,Thriller", "", 130, "dark_scifi")]
    [InlineData("Science Fiction,Adventure", "space opera", 130, "")]
    [InlineData("Comedy", "", 110, "light_comedy")]
    [InlineData("Comedy", "", 111, "")]
    [InlineData("Comedy,Drama", "", 100, "")]
    [InlineData("Drama", "Based on True Story", 130, "true_story")]
    [InlineData("Drama", "time loop", 130, "mind_bending")]
    public void Of_FollowsTheRules(string genres, string keywords, int runtime, string expected)
    {
        MoodShelves.Of(genres.Split(','), keywords.Split(','), runtime, null)
            .Should().Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Of_WhenRatingIsNeeded_IgnoresUnratedAndPoorMovies()
    {
        string[] genres = ["Thriller", "Crime"];

        MoodShelves.Of(genres, [], 90, new MovieRatings(8, 90, null, null))
            .Should().Equal("suspense", "short_evening");
        MoodShelves.Of(genres, [], 90, new MovieRatings(5, 40, null, null)).Should().BeEmpty();
        MoodShelves.Of(genres, [], 90, null).Should().BeEmpty();
        MoodShelves.Of(null, [], null, null).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Alien Collection", "Alien")]
    [InlineData("James Bond - Kolekcja", "James Bond")]
    [InlineData("Obcy (Kolekcja)", "Obcy")]
    [InlineData("Kolekcja Matrix", "Matrix")]
    public async Task GetAsync_ReadsKeywordsAndSaga(string name, string expected)
    {
        TmdbMovieThemesClient client = CreateClient(
            HttpStatusCode.OK,
            """{"release_date":"1979-05-25","belongs_to_collection":{"id":8091,"name":"NAME"},"keywords":{"keywords":[{"id":1,"name":"android"}]}}"""
                .Replace("NAME", name, StringComparison.Ordinal));

        MovieThemes? themes = await client.GetAsync(348, CancellationToken.None);

        themes!.Keywords.Should().Equal("android");
        themes.SagaId.Should().Be(8091);
        themes.SagaName.Should().Be(expected);
        themes.ReleaseDate.Should().Be(new DateOnly(1979, 5, 25));
    }

    [Fact]
    public async Task GetAsync_TellsUnknownMovieFromFailure()
    {
        (await CreateClient(HttpStatusCode.NotFound, "{}").GetAsync(1, CancellationToken.None))!
            .Keywords.Should().BeEmpty();
        (await CreateClient(HttpStatusCode.TooManyRequests, "{}").GetAsync(1, CancellationToken.None))
            .Should().BeNull();
    }

    private static TmdbMovieThemesClient CreateClient(HttpStatusCode status, string body)
    {
        return new TmdbMovieThemesClient(
            new HttpClient(new FixedHandler(status, body)),
            Options.Create(new TmdbOptions { AccessToken = "test-token" }),
            Options.Create(new JustWatchOptions()),
            NullLogger<TmdbMovieThemesClient>.Instance);
    }

    private sealed class FixedHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
