namespace Apap.Games.AzurPromilia;

public static class GameStartPolicy
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public static bool Retry(int attempt, bool timeout, bool cancelled) =>
        attempt == 0 && timeout && !cancelled;

    public static bool CanRestart(string page, string overlay, bool alert) =>
        !string.IsNullOrWhiteSpace(page) && page is not ("ap.unknown" or "ap.loading" or "ap.title") &&
        string.IsNullOrEmpty(overlay) && !alert;
}
