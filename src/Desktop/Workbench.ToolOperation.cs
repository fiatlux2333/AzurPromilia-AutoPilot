namespace Apap.Desktop;

internal sealed partial class Workbench
{
    // A playlist read only finishes the operation on failure. The editor reports the local save result.
    private sealed class ToolOperation(string tool, string action)
    {
        private readonly long _started = Environment.TickCount64;
        public string Action = action;
        public string? PackId;
        public string? Version;

        public void Finish(RecentLog log, string result, int? count = null, long? durationMs = null, string breakdown = "")
        {
            if (tool == "community" && Action is ("list" or "open") && result == "ok") return;
            string detail = $"tool={tool} action={Action} durationMs={durationMs ?? Environment.TickCount64 - _started}";
            if (PackFiles.ValidName(PackId)) detail += $" pack={PackId}";
            if (PackFiles.ValidName(Version) && System.Version.TryParse(Version, out _)) detail += $" version={Version}";
            if (count != null) detail += $" count={count}{breakdown}";
            log.Add(Action == "importPack" && result == "ok" ? "pack.imported" : "tool.operation", $"{detail} result={result}");
        }
    }
}
