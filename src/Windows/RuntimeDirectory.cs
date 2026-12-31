namespace Apap.Windows;

// Self-contained releases keep the bundled .NET runtime and child session host
// under runtime/; development output keeps both flat next to the workbench.
internal static class RuntimeDirectory
{
    internal const string Name = "runtime";
    internal const string HostName = "apap_child_session_host.exe";

    // The previous release's updater moves files but leaves the old locale folders behind.
    internal static void CleanLegacyLocales()
    {
        var root = AppContext.BaseDirectory;
        foreach (var locale in new[] { "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant" })
        {
            var path = Path.Combine(root, locale);
            if (!Directory.Exists(path) || !Directory.Exists(Path.Combine(root, Name, locale))) continue;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(path, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Non-empty, locked or protected directories stay in place.
            }
        }
    }

    internal static string LocateHost(string directory)
    {
        var runtime = Path.Combine(directory, Name);
        var host = Path.Combine(runtime, HostName);
        // Local-only releases also ship runtime/coreclr.dll. Ignore stale root hosts.
        return Present(host) || Present(Path.Combine(runtime, "coreclr.dll"))
            ? host : Path.Combine(directory, HostName);
    }

    // File.Exists also returns false on access errors, which must not select a different host.
    static bool Present(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
