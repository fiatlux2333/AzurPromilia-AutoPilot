using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CommunityObservationChecks()
    {
        static bool Accepts(int version, object query, object? reference = null)
        {
            var node = JsonSerializer.SerializeToElement(query);
            var permission = node.GetProperty("op").GetString() == "nav.locate" ? "nav.read" : "scene.read";
            var body = JsonSerializer.SerializeToElement(new
            {
                schemaVersion = version, capabilities = new[] { permission }, entry = "read",
                parameters = new { }, outputs = new { value = "integer" },
                nodes = new
                {
                    read = node,
                    done = new { op = "finish", status = "success", values = new { value = reference ?? 0 } }
                }
            });
            try { return CommunityProgram.Parse(body).SchemaVersion == version; }
            catch (DataError error) when (error.Key == "community.schema") { return false; }
        }

        foreach (var page in new[] { "ap.mail", "ap.daily", "ap.title" })
        {
            var wait = new { op = "scene.wait", page, timeoutMs = 1000, onMatch = "done", onTimeout = "done" };
            var select = new { op = "scene.select", timeoutMs = 1000, onTimeout = "done",
                routes = new Dictionary<string, string> { ["ap.world"] = "done", [page] = "done" } };
            Check(Accepts(2, wait) && Accepts(2, select) && !Accepts(1, wait) && !Accepts(1, select), page);
        }
        static object Match(object where) => new { op = "scene.match", where, timeoutMs = 1000,
            onMatch = "done", onMismatch = "done", onTimeout = "done" };
        var bar = Match(new { enemyBar = true });
        Check(Accepts(2, bar) && !Accepts(1, bar), "enemy bar version");
        Check(!Accepts(2, Match(new { enemyBar = false })) &&
            !Accepts(2, Match(new { enemyBar = true, combat = false })), "enemy bar evidence");

        var locate = new { op = "nav.locate", mapId = "sprout-valley", mapVersion = "1",
            timeoutMs = 1000, onMatch = "done", onTimeout = "done" };
        foreach (var field in new[] { "x", "y" })
        {
            var read = new { @ref = "read", field, fallback = -1 };
            Check(Accepts(2, locate, read) && !Accepts(1, locate, read) && !Accepts(2, bar, read), field);
            Check(!Accepts(2, locate, new { @ref = "read", field }), field + " requires fallback");
        }
        var distance = new { @ref = "read", field = "distanceM", fallback = -1 };
        var near = new { locate.op, locate.mapId, locate.mapVersion, locate.timeoutMs,
            locate.onMatch, locate.onTimeout, target = new { x = 0, y = 0, radiusM = 1 } };
        Check(!Accepts(2, locate, distance) && Accepts(1, near, distance) && Accepts(2, near, distance),
            "distance requires target");
        static int Read(string field, double? n) => CommunityProgram.IntegerResult(field, n, int.MaxValue, -1);
        Check(Read("x", 0) == 0 && Read("y", 2.5) == 3 && Read("x", 2.1) == 2 &&
            Read("distanceM", 2.1) == 3, "coordinate and distance rounding");
        Check(Read("x", null) == -1 && Read("y", double.NaN) == -1 && Read("distanceM", null) == -1 &&
            Read("x", double.PositiveInfinity) == -1 && Read("y", -0.1) == -1, "missing location data");
    }
}
