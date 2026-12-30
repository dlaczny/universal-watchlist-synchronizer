using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Watchlist.Application;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TraktExportServiceTests
{
    private const string Activities = """{"all":"2026-12-30T08:00:00.000Z"}""";

    [Fact]
    public async Task ExportAsync_ReadsEveryPageOfEverySectionAndKeepsRawItems()
    {
        FakeTrakt trakt = new(path => path switch
        {
            "/sync/history/movies?page=1&limit=2" => """[{"id":3,"movie":{"ids":{"imdb":"tt1"}}},{"id":2}]""",
            "/sync/history/movies?page=2&limit=2" => """[{"id":1}]""",
            "/sync/history/episodes?page=1&limit=2" => """[{"id":9},{"id":8}]""",
            "/sync/ratings/seasons?page=1&limit=2" => """[{"rating":8,"season":{"number":1}}]""",
            "/users/hidden/dropped?type=show&page=1&limit=2" => """[{"show":{"ids":{"trakt":5}}}]""",
            "/users/me/lists" => """[{"name":"Anime","ids":{"trakt":70}},{"name":"Empty","ids":{"trakt":71}}]""",
            "/users/me/lists/70/items?page=1&limit=2" => """[{"id":1,"type":"show"}]""",
            _ => null
        });

        TraktExport export = await CreateService(trakt).ExportAsync(CancellationToken.None);

        export.Version.Should().Be(1);
        export.Counts.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["history/movies"] = 3,
            ["history/episodes"] = 2,
            ["ratings/movies"] = 0,
            ["ratings/shows"] = 0,
            ["ratings/seasons"] = 1,
            ["ratings/episodes"] = 0,
            ["watchlist/movies"] = 0,
            ["watchlist/shows"] = 0,
            ["watchlist/seasons"] = 0,
            ["watchlist/episodes"] = 0,
            ["dropped/shows"] = 1,
            ["lists"] = 2,
            ["lists/items"] = 1
        });
        export.Data["history/movies"][0].GetRawText().Should().Be("""{"id":3,"movie":{"ids":{"imdb":"tt1"}}}""");
        export.Lists.Select(list => list.Items.Count).Should().Equal(1, 0);
        trakt.Methods.Should().OnlyContain(method => method == HttpMethod.Get);
    }

    [Theory]
    [InlineData("/sync/history/episodes?page=2&limit=2", HttpStatusCode.InternalServerError)]
    [InlineData("/users/me/lists", HttpStatusCode.BadGateway)]
    public async Task ExportAsync_FailsWhenAnyPartCannotBeRead(string path, HttpStatusCode status)
    {
        FakeTrakt trakt = new(
            requested => requested == "/sync/history/episodes?page=1&limit=2" ? """[{"id":9},{"id":8}]""" : null,
            requested => requested == path ? status : HttpStatusCode.OK);

        Func<Task> export = () => CreateService(trakt).ExportAsync(CancellationToken.None);

        await export.Should().ThrowAsync<TraktUnavailableException>();
    }

    [Fact]
    public async Task ExportAsync_FailsWhenAPageRepeatsAnItem()
    {
        FakeTrakt trakt = new(path => path.StartsWith("/sync/history/movies", StringComparison.Ordinal)
            ? """[{"id":1}]"""
            : null);

        Func<Task> export = () => CreateService(trakt).ExportAsync(CancellationToken.None);

        await export.Should().ThrowAsync<TraktParseException>();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(int.MaxValue, false)]
    public async Task ExportAsync_StartsAgainWhenTheAccountChanges(int changes, bool finishes)
    {
        int reads = 0;
        FakeTrakt trakt = new(path => path == "/sync/last_activities"
            ? $$"""{"all":"{{Math.Min(reads++, changes)}}"}"""
            : null);

        Func<Task> export = () => CreateService(trakt).ExportAsync(CancellationToken.None);

        if (finishes)
        {
            await export.Should().NotThrowAsync();
            reads.Should().Be(4);
        }
        else
        {
            await export.Should().ThrowAsync<TraktUnavailableException>();
            reads.Should().Be(6);
        }
    }

    private static TraktExportService CreateService(FakeTrakt trakt)
    {
        TraktTvClient client = new(
            trakt,
            Options.Create(new TraktOptions { ClientId = "client-id", PageSize = 2 }));
        return new TraktExportService(new FixedToken(), client, TimeProvider.System);
    }

    private sealed class FixedToken : ITraktAccessTokenProvider
    {
        public Task<string> GetValidAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("token");

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken) => Task.FromResult("token");
    }

    private sealed class FakeTrakt(
        Func<string, string?> body,
        Func<string, HttpStatusCode>? status = null) : HttpMessageHandler, IHttpClientFactory
    {
        public List<HttpMethod> Methods { get; } = [];

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("https://api.trakt.tv") };
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            string path = request.RequestUri!.PathAndQuery;
            return Task.FromResult(new HttpResponseMessage(status?.Invoke(path) ?? HttpStatusCode.OK)
            {
                Content = new StringContent(
                    body(path) ?? (path == "/sync/last_activities" ? Activities : "[]"),
                    Encoding.UTF8,
                    "application/json")
            });
        }
    }
}
