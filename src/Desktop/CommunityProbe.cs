using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

// Offline author queries only. No profile, workbench, game session or input channel.
internal static class CommunityProbe
{
    internal static async Task<int> RunAsync(string[] args, string content)
    {
        object result;
        int code = 2;
        try
        {
            if (args is not ["--community-probe", var file]) throw new DataError("cli.arguments");
            var root = Path.Combine(content, "games", GameLibrary.GameId);
            if (file == "--routes") result = new { routes = GameLibrary.BundledPatrols(root) };
            else
            {
                using var frame = GameVision.Photograph(File.ReadAllBytes(file));
                var graph = new PageGraph(JsonFile.Read<PageSet>(Path.Combine(root, "navigation.json")));
                using var vision = new GameVision(Path.Combine(root, "visual"), "zh-CN", GameDevice.ReadTextAsync,
                    Path.Combine(root, "models"), graph);
                var signals = await CommunityObservation.ProbeAsync(vision, frame, root, CancellationToken.None);
                result = new { page = signals == null ? null : "ap.world", signals };
            }
            code = 0;
        }
        catch (Exception error)
        {
            result = new { error = error is DataError data ? data.Key : "community.probe", kind = error.GetType().Name };
        }
        try
        {
            using var output = Console.OpenStandardOutput();
            await JsonSerializer.SerializeAsync(output, result);
        }
        catch (IOException) { return 2; }
        return code;
    }
}
