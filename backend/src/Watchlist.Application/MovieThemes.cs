namespace Watchlist.Application;

/// <summary>TMDB facts behind the mood shelves and sagas. Keywords are in English.</summary>
public sealed record MovieThemes(
    int TmdbId,
    IReadOnlyList<string> Keywords,
    int? SagaId,
    string? SagaName,
    DateOnly? ReleaseDate,
    DateTimeOffset UpdatedAt);

/// <summary>A film series, for example James Bond. Its films are watched in release order.</summary>
public sealed record MovieSagaDto(int Id, string Name, DateOnly? ReleaseDate);

public interface IMovieThemesClient
{
    /// <summary>Returns null when the source is not available. An unknown movie has no themes.</summary>
    Task<MovieThemes?> GetAsync(int tmdbId, CancellationToken cancellationToken);
}

public interface IMovieThemesRepository
{
    Task<IReadOnlyDictionary<int, MovieThemes>> GetAllAsync(CancellationToken cancellationToken);

    Task SaveAsync(MovieThemes themes, CancellationToken cancellationToken);
}
