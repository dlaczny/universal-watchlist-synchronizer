namespace Watchlist.Application;

/// <summary>
/// Base type for redacted Scrob source failures.
/// </summary>
public abstract class ScrobSourceException(string message) : Exception(message);

/// <summary>
/// Reports an unavailable or unsuccessful Scrob dependency read.
/// </summary>
public sealed class ScrobSourceUnavailableException()
    : ScrobSourceException("The Scrob source is unavailable.");

/// <summary>
/// Reports a malformed or incomplete Scrob response.
/// </summary>
public sealed class ScrobSourceMalformedException()
    : ScrobSourceException("The Scrob response could not be parsed.");

/// <summary>
/// Reports a complete-source invariant failure.
/// </summary>
public sealed class ScrobSourceSnapshotRejectedException()
    : ScrobSourceException("The Scrob source snapshot was rejected.");

/// <summary>
/// Reports a Scrob source change observed across one full collection.
/// </summary>
public sealed class ScrobSourceRaceException()
    : ScrobSourceException("The Scrob source changed during collection.");
