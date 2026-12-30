namespace PageRank_Crawler.Crawling;

internal static class ChromeRecycle
{
    internal static bool IsHungFailure(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return false;

        if (HasHungMarker(error))
            return true;

        return error.Contains("Timeout of", StringComparison.OrdinalIgnoreCase)
            && error.Contains("exceeded", StringComparison.OrdinalIgnoreCase)
            && !error.Contains("Navigation timeout", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasHungMarker(string error)
        => error.Contains("Timeout of 180000", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Protocol error", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Target closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Session closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Connection closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Browser closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Browser has disconnected", StringComparison.OrdinalIgnoreCase)
            || error.Contains("WebSocket is not open", StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldRestart(int rendersSinceLaunch, int hungStreak, int restartAfterPages, int restartAfterHungRenders)
    {
        if (restartAfterPages > 0 && rendersSinceLaunch >= restartAfterPages)
            return true;
        return restartAfterHungRenders > 0 && hungStreak >= restartAfterHungRenders;
    }
}
