namespace Apap.Desktop;

// A child may request a check, but only the paths confirmed on the main desktop authorize a close.
internal sealed record DesktopClients(string Game, string Launcher, int Epoch, long Until)
{
    internal string? Check((string Game, string Launcher)? approved, int epoch, long now)
    {
        if (Epoch != epoch || now >= Until) return "error.cancelled";
        if (approved is not { } paths || !paths.Game.Equals(Game, StringComparison.OrdinalIgnoreCase) ||
            !paths.Launcher.Equals(Launcher, StringComparison.OrdinalIgnoreCase)) return "session.pathsChanged";
        return null;
    }
}
