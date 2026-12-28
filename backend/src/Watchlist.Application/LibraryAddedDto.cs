namespace Watchlist.Application;

/// <param name="EpisodeCount">Episodes of this season that were added within a day before <paramref name="AddedAt"/>.</param>
public sealed record LibraryAddedDto(DateTimeOffset AddedAt, int SeasonNumber, int EpisodeNumber, int EpisodeCount);
