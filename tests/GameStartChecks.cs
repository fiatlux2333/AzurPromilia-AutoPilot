using Apap.Desktop;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckGameStartPolicy()
    {
        Check(GameStartPolicy.Timeout == TimeSpan.FromMinutes(5), "game start timeout is five minutes");
        Check(GameStartPolicy.Retry(0, true, false), "first timeout allows a retry");
        Check(!GameStartPolicy.Retry(1, true, false), "second timeout stops retries");
        Check(!GameStartPolicy.Retry(0, true, true), "manual cancellation overrides timeout");
        Check(!GameStartPolicy.Retry(0, false, false), "other failures stop retries");

        Check(GameStartPolicy.CanRestart("ap.world", "", false), "clear world page allows restart");
        foreach (var page in new[] { "", " ", "ap.unknown", "ap.loading", "ap.title" })
            Check(!GameStartPolicy.CanRestart(page, "", false), $"protected page '{page}' blocks restart");
        Check(!GameStartPolicy.CanRestart("ap.world", "dialog", false), "overlay blocks restart");
        Check(!GameStartPolicy.CanRestart("ap.world", "", true), "alert blocks restart");

        var request = new DesktopClients(@"C:\Game\game.exe", @"C:\Game\launcher.exe", 2, 100);
        var paths = (request.Game, request.Launcher);
        Check(request.Check(paths, 2, 99) == null, "approved desktop paths before expiry");
        Check(request.Check(null, 2, 99) == "session.pathsChanged", "missing desktop approval");
        Check(request.Check((@"D:\Game\game.exe", paths.Launcher), 2, 99) == "session.pathsChanged" &&
            request.Check((paths.Game, @"D:\Game\launcher.exe"), 2, 99) == "session.pathsChanged", "both paths must match");
        Check(request.Check(paths, 2, 100) == "error.cancelled", "expired desktop close");
        Check(request.Check(paths, 3, 99) == "error.cancelled", "emergency stop invalidates desktop close");
    }
}
