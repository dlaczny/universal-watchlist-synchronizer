using FluentAssertions;
using MongoDB.Bson;
using Watchlist.Application;
using Watchlist.Domain;
using Watchlist.Infrastructure;

namespace Watchlist.Application.Tests;

public sealed class TvSchemaV3LifecycleTests
{
    [Fact]
    public void EvaluateV3_NewScrobMembership_EmitsTmdbKeyedAddedEvent()
    {
        DateTimeOffset now = new(2026, 8, 5, 12, 0, 0, TimeSpan.Zero);
        TvLifecycleEvaluator evaluator = new();

        TvLifecycleDecision decision = evaluator.EvaluateV3(
            previous: null,
            tmdbId: 123,
            presentInCurrentCatalog: true,
            sourceMembership: new TvSourceMembership(true, false),
            airedEpisodes: 0,
            completedEpisodes: 0,
            generationKind: TvGenerationKind.ScheduledFull,
            generationId: "generation-v3",
            occurredAt: now);

        decision.State.Should().Be(TvLifecycleState.Active);
        decision.Event.Should().NotBeNull();
        decision.Event!.Id.Should().Be("tv:tmdb:123:1:added");
        decision.Event.TmdbId.Should().Be(123);
        decision.Event.TraktId.Should().BeNull();
        MongoTvLifecycleEventDocument document =
            MongoTvLifecycleEventDocument.FromDomain(decision.Event);
        BsonDocument bson = document.ToBsonDocument();
        bson.Contains("traktId").Should().BeFalse();
        bson["tmdbId"].AsInt32.Should().Be(123);
        document.ToDomain().Should().BeEquivalentTo(decision.Event);
    }
}
