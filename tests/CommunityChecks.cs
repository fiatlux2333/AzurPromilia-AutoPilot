using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CommunityChecks()
    {
        string Sample(string name)
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream("community." + name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        var world = Sample("world-ready");
        var host = new Version(1, 0, 0);
        CommunityProgram Read(string body, bool publish = false, string member = "plugin.json", string? checksum = null)
        {
            var meta = new
            {
                id = "example.world-ready", title = "World", author = "Author", description = "Read only",
                type = "plugin", game = "azur-promilia", mapId = "", locale = "zh-CN", minHost = "0.0.0",
                version = "1.0.0", files = new Dictionary<string, string>
                { ["plugin.json"] = checksum ?? CommunityArchive.Hash(Encoding.UTF8.GetBytes(body)) }
            };
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Add(string name, string content)
                {
                    using var stream = zip.CreateEntry(name).Open();
                    stream.Write(Encoding.UTF8.GetBytes(content));
                }
                Add("manifest.json", JsonSerializer.Serialize(meta));
                Add(member, body);
            }
            var parsed = CommunityArchive.Parse(bytes.ToArray(), "azur-promilia", host, "zh-CN", publish);
            return CommunityProgram.Parse(parsed.Program);
        }
        void Reject(Action action, string reason, string field)
        {
            try { action(); }
            catch (DataError error)
            {
                Check(error.Key == reason, $"community {field}: {error.Key} expected {reason}");
                return;
            }
            throw new InvalidOperationException("accepted " + field);
        }

        Check(!PackFiles.Supports("plugin") && new[] { "route", "map", "visual", "strategy", "playlist" }
            .All(PackFiles.Supports), "legacy resource types remain independent");
        Check(Read(world).Actions.ContainsKey("main"), "manual shorthand");
        Check(Read(Sample("codex-list")).Capabilities.Contains("codex.read"), "catalog permission");
        Check(Read(Sample("home-drafts")).View?.GetProperty("slots").GetInt32() == 4, "slot draft");
        Reject(() => Read(world, true), "community.localOnly", "minHost");
        Reject(() => Read(world, member: "../plugin.json"), "community.archive", "member");
        Reject(() => Read(world, checksum: new string('0', 64)), "community.digest", "member digest");
        Reject(() => Read(world.Insert(1, "\"entry\":\"observe\",")), "community.schema", "duplicate");
        string material = Sample("material-plan");
        string guide = Sample("scene-guide");
        string signals = Sample("world-signals");
        string nav = Sample("map-check"), patrolRequest = Sample("patrol-request");
        var locations = Read(nav);
        Check(locations.Capabilities.SequenceEqual(["nav.read"]) && locations.Actions.Count == 2, "navigation permission");
        Reject(() => locations.Run("near", JsonElement.Parse("""{"radius":25}"""), null, CancellationToken.None)
            .GetAwaiter().GetResult(), "community.permission", "location needs an observer");
        var request = Read(patrolRequest);
        string movement = Sample("goto-check");
        var go = Read(movement);
        var follow = Read(Sample("patrol-followup"));
        var destinationArgs = JsonElement.Parse("""{"radius":5,"x":961,"y":558}""");
        var proposal = go.Run("go", destinationArgs, null, CancellationToken.None).GetAwaiter().GetResult();
        Check(proposal.GetProperty("status").GetString() == "confirmation" &&
            proposal.GetProperty("node").GetString() == "move" && !proposal.TryGetProperty("jobs", out _),
            "navigation only proposes a target");
        foreach (var atlas in new[] { new AtlasInfo(), new AtlasInfo("felis") })
        {
            var route = Read(movement.Replace("sprout-valley", atlas.Id))
                .Destination("go", "move", destinationArgs, atlas, "target").Checked(atlas);
            Check(route.Points is [{ X: 961, Y: 558, Kind: WaypointKind.Stop, Travel: Travel.Ground,
                Teleport: null, Actions: null, Interaction: "" }] && !route.Loop && !route.Flight &&
                route.PreviewReason() == null && RoutePurpose.Accepts(route, "patrol"), "one ground stop " + atlas.Id);
            Check(Math.Abs(route.Points[0].Radius / atlas.UnitsPerMeter - 5) < 1e-8, "goal radius " + atlas.Id);
        }
        Reject(() => go.Destination("go", "move", destinationArgs, new(Version: "2"), "target"), "route.version", "stale atlas");
        Reject(() => go.Destination("go", "move", destinationArgs, new(Width: 100), "target"), "community.range", "outside map");
        Reject(() => go.Run("review", destinationArgs, null, CancellationToken.None).GetAwaiter().GetResult(),
            "community.permission", "no task reader");
        // Pure protocol mapping. No engine, frame source or input device is created.
        foreach (string state in new[] { "done", "partial", "failed", "stopped", "unavailable", "missing" })
        {
            int count = state is "done" or "partial" ? 5 : 4;
            var history = new HistoryRow(17, default, "patrol", "route", "task." + state, count, 5, 1500, "id");
            var log = ModuleLog.FromRun(history, new("patrol", "id"), new(1, 0, 1, 2), null, true,
                default, new() { ["skipped"] = state == "partial" ? 1 : 0 }, "", []);
            var receipt = CommunityProgram.TaskResult.From(log);
            var read = go.Run("review", destinationArgs, null, CancellationToken.None, q =>
            {
                Check(q == new CommunityProgram.TaskQuery("go", "move", 900), "result selector");
                return receipt;
            }).GetAwaiter().GetResult();
            var values = read.GetProperty("values");
            Check(values.GetProperty("known").GetBoolean() == (state != "missing") &&
                values.GetProperty("arrived").GetBoolean() == (state == "done"), "result branch " + state);
            var task = read.GetProperty("observations")[0].GetProperty("task");
            Check(state == "missing" ? task.ValueKind == JsonValueKind.Null :
                task.GetProperty("status").GetString() == state && task.GetProperty("attemptId").GetInt64() == 17 &&
                task.GetProperty("retry").GetInt32() == 2 && task.GetProperty("durationMs").GetInt64() == 1500 &&
                task.GetProperty("count").GetInt32() == count && task.GetProperty("total").GetInt32() == 5 &&
                (task.GetProperty("skipped").ValueKind == JsonValueKind.Number) == (state is "done" or "partial"),
                "task projection " + state);
            JsonElement Continue() => follow.Run("follow", JsonElement.Parse("{}"), null, CancellationToken.None,
                _ => receipt).GetAwaiter().GetResult();
            if (state == "done") Reject(() => Continue(), "community.permission", "fresh position still required");
            else Check(Continue().GetProperty("status").GetString() == "partial", "no follow-up " + state);
        }
        // Cover nullable counts independently of terminal status and elapsed time.
        var metrics = JsonNode.Parse(movement)!;
        var review = metrics["actions"]!["review"]!.AsObject();
        review.Remove("outputLabels");
        review["outputs"] = JsonNode.Parse("""{"known":"boolean","progress":"integer","size":"integer","misses":"integer","retries":"integer"}""");
        foreach (string key in new[] { "yes", "no", "unknown" })
            review["nodes"]![key]!["values"] = JsonNode.Parse("""
                {"known":{"ref":"last","field":"available"},"progress":{"ref":"last","field":"count","fallback":-1},
                 "size":{"ref":"last","field":"total","fallback":-1},"misses":{"ref":"last","field":"skipped","fallback":-1},
                 "retries":{"ref":"last","field":"retry","fallback":-1}}
                """);
        var metricsProgram = Read(metrics.ToJsonString());
        foreach (var record in new CommunityProgram.TaskResult?[] { null, new("done", 1, 0, 0, 0, 10, 0),
            new("failed", 2, 0, 5, 0, null, null), new("partial", 3, 0, 2, 10, 10, 3) })
        {
            var result = metricsProgram.Run("review", destinationArgs, null, CancellationToken.None, _ => record).GetAwaiter().GetResult();
            var expected = new { known = record != null, progress = record?.Count ?? -1, size = record?.Total ?? -1,
                misses = record?.Skipped ?? -1, retries = record?.Retry ?? -1 };
            Check(JsonElement.DeepEquals(result.GetProperty("values"), JsonSerializer.SerializeToElement(expected)), "count fallbacks");
        }
        var rewards = Sample("reward-check");
        var reward = Read(rewards);
        foreach (var category in new[] { "daily", "mail" })
        {
            var offered = reward.Run(category, JsonElement.Parse("{}"), null, CancellationToken.None).GetAwaiter().GetResult();
            Check(offered.GetProperty("status").GetString() == "confirmation" &&
                offered.GetProperty("op").GetString() == "task." + category, "confirm one " + category);
            foreach (var (state, output, ms, claimed, empty, slow) in new[]
            {
                ("done", "reward.received", 29001, true, false, true),
                ("done", "reward.none", 29000, false, true, false),
                ("done", "other", 30001, false, false, true),
                ("partial", "reward.received", 30000, true, false, false),
                ("failed", "reward.received", 30000, false, false, false),
                ("missing", "", 0, false, false, false)
            })
            {
                var history = new HistoryRow(31, default, "rewards", "", "task." + state, 1, 1, ms, "");
                var log = ModuleLog.FromRun(history, new("rewards", Category: category), new(1, 0, 1, 0), null,
                    true, default, new() { ["result"] = output }, "", []);
                var check = reward.Run(category + "Result", JsonElement.Parse("""{"limit":30}"""), null, CancellationToken.None,
                    q => q == new CommunityProgram.TaskQuery(category, "claim", 900) ? CommunityProgram.TaskResult.From(log)
                        : throw new InvalidDataException()).GetAwaiter().GetResult();
                var expected = new { claimed, empty, seconds = state == "missing" ? -1 : (ms + 999) / 1000, slow };
                Check(check.GetProperty("status").GetString() == (state == "done" ? "success" : "partial") &&
                    JsonElement.DeepEquals(check.GetProperty("values"), JsonSerializer.SerializeToElement(expected)),
                    $"reward evidence and duration {category} {state} {ms}");
            }
        }
        var pending = request.Run("request", JsonElement.Parse("{}"), null, CancellationToken.None).GetAwaiter().GetResult();
        Check(pending.GetProperty("status").GetString() == "confirmation" &&
            pending.GetProperty("node").GetString() == "offer" && !pending.TryGetProperty("jobs", out _) &&
            pending.GetProperty("observations").GetArrayLength() == 0, "terminal patrol only proposes a route");
        Check(Read(nav.Replace("sprout-valley", "felis")).Actions.Count == 2, "alternate atlas");
        var signalPlugin = Read(signals);
        Check(signalPlugin.Actions.Count == 2 && signalPlugin.Capabilities.SequenceEqual(["scene.read"]), "world predicates");
        Reject(() => signalPlugin.Run("onFoot", JsonElement.Parse("{}"), null, CancellationToken.None)
            .GetAwaiter().GetResult(), "community.permission", "conditions need an observer");
        var condition = JsonNode.Parse(signals)!;
        foreach (var signal in CommunityProgram.WorldSignals)
        {
            condition["actions"]!["battle"]!["nodes"]!["check"]!["where"] = new JsonObject { [signal] = true };
            Check(Read(condition.ToJsonString()).Actions.ContainsKey("battle"), "signal " + signal);
        }
        Check(Read(guide).Actions.Count == 2, "scene routes at 30 second path limit");
        foreach (string page in new[] { "ap.menu", "ap.map", "ap.region" })
            Check(Read(world.Replace("ap.world", page)).Capabilities.SequenceEqual(["scene.read"]), "wait " + page);
        foreach (var (sample, tests) in new[] { (world, "cases"), (material, "action-cases"), (guide, "scene-cases"),
            (signals, "signal-cases"), (nav, "nav-cases"), (patrolRequest, "patrol-cases"), (movement, "task-cases"),
            (rewards, "reference-cases") })
        foreach (var test in JsonElement.Parse(Sample(tests)).EnumerateArray())
        {
            string field = test[0].GetString()!;
            var path = field.Split('.');
            var p = JsonNode.Parse(sample)!;
            var parent = path[..^1].Aggregate(p, (node, part) => node[part]!);
            parent[path[^1]] = JsonNode.Parse(test[1].GetRawText());
            Reject(() => Read(p.ToJsonString()), test[2].GetString()!, field);
        }

        var planner = Read(material);
        foreach (var test in JsonElement.Parse(Sample("calculations")).EnumerateArray())
        {
            string key = test[0].GetString()!;
            var args = planner.Actions[key].GetProperty("parameters").EnumerateObject()
                .ToDictionary(f => f.Name, f => f.Value.GetProperty("default"));
            foreach (var change in test[1].EnumerateObject()) args[change.Name] = change.Value;
            var data = JsonSerializer.SerializeToElement(args);
            var result = planner.Run(key, data, null, CancellationToken.None).GetAwaiter().GetResult();
            Check(JsonElement.DeepEquals(result.GetProperty("values"), test[2]), $"community calculation {test}");
            planner.ValidatePresets(JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement[]> { [key] = [data] }));
        }
        Reject(() => planner.ValidatePresets(JsonElement.Parse("""{"plan":[]}""")), "community.schema", "no presets");
        Reject(() => planner.ValidatePresets(JsonElement.Parse("""{"budget":[{"goal":0,"owned":2,"rate":4,"rounds":6}]}""")),
            "community.range", "preset bounds");
        Reject(() => Read(world).ValidatePresets(JsonElement.Parse("{}")), "community.permission", "saving without permission");
        Reject(() => Read(world).Run("main", JsonElement.Parse("""{"waitMs":1500}"""), null, CancellationToken.None)
            .GetAwaiter().GetResult(), "community.permission", "no observer");
        var mixed = JsonNode.Parse(material)!.AsObject();
        mixed["view"] = JsonNode.Parse(Sample("home-drafts"))!["view"]!.DeepClone();
        Check(Read(mixed.ToJsonString()).Actions.Count == 2, "panel with independent actions");
        mixed.Remove("view");
        mixed.Remove("presets");
        mixed["capabilities"] = new JsonArray();
        Check(Read(mixed.ToJsonString()).Capabilities.Length == 0, "pure calculations without access");

        var optional = JsonNode.Parse(world)!.AsObject();
        optional["entry"] = "check";
        optional["nodes"]!["check"] = JsonNode.Parse(
            """{"op":"branch","condition":{"param":"observeNow"},"onTrue":"observe","onFalse":"unknown"}""");
        optional["parameters"]!["observeNow"] = JsonNode.Parse("""{"type":"boolean","label":"Observe","default":false}""");
        var conditional = Read(optional.ToJsonString());
        var skipped = conditional.Run("main", JsonElement.Parse("""{"waitMs":2000,"observeNow":false}"""), null,
            CancellationToken.None).GetAwaiter().GetResult();
        Check(skipped.GetProperty("status").GetString() == "partial", "skipped observation needs no device");
        optional["capabilities"] = new JsonArray();
        Reject(() => Read(optional.ToJsonString()), "community.permission", "branch hides observation");
        Reject(() => planner.ValidatePresets(JsonElement.Parse("""{"plan":[{},{},{},{},{},{},{},{},{}]}""")),
            "community.schema", "preset limit");

        var action = JsonNode.Parse(world)!.AsObject();
        action.Remove("capabilities");
        action.Remove("schemaVersion");
        action["sources"] = new JsonArray("manual");
        action["label"] = "Check";
        var multi = new { schemaVersion = 1, capabilities = new[] { "scene.read" }, actions = new { first = action, second = action } };
        Check(Read(JsonSerializer.Serialize(multi)).Actions.Count == 2, "two manual commands");
        action["sources"] = new JsonArray("workflow");
        Reject(() => Read(JsonSerializer.Serialize(multi)), "community.schema", "workflow");
    }
}
