namespace Watchlist.Application;

internal static class TvEnrichmentErrorClassifier
{
    internal static bool IsProviderFailure(string error)
    {
        return error.Contains("_providers;", StringComparison.Ordinal);
    }
}
