using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static class LayerUpdateChecks
{
    public static void Run()
    {
        const string json = """
            {"schemaVersion":2,"capabilities":["state.write","map.layer"],
             "view":{"source":"dashboard","tabs":[{"label":"A","blocks":[
               {"key":"flag","label":"Flag","kind":"toggle","initial":false},
               {"key":"map","label":"Map","kind":"map"}]}],
             "layers":[{"id":"ore","label":"Ore","mapId":"felis","mapVersion":"v1",
               "color":"#123456","kind":"pins","points":[[1,2]]}]}}
            """;
        static CommunityProgram Parse(string value) => CommunityProgram.Parse(JsonElement.Parse(value));
        var first = Parse(json);
        var next = Parse(json.Replace("[1,2]", "[3,4]").Replace("#123456", "#abcdef"));
        var item = new CommunityItem("demo.map", "1", "Map", "A", "D", "a", "m", first.Capabilities, "1");
        var current = new CommunityInstall("local", item, true);
        var target = new CommunityInstall("local", item with { Version = "2", Digest = "b" });
        CommunityLayerUpdate.Validate(current, first, target, next);
        CommunityLayerUpdate.Validate(current, first, target, next with { Capabilities = ["map.layer", "state.write"] });
        CommunityLayerUpdate.Validate(current with { Source = "hub" }, first, target with { Source = "hub" }, next);
        var state = JsonElement.Parse("""{"map":["ore"],"flag":true}""");
        CommunityDashboard.ValidateState(next.View!.Value, state, null);
        var layer = CommunityDashboard.Selected(next.View.Value, state).Single();
        var atlas = new AtlasInfo("felis", "v1", HasImage: true);
        if (!CommunityDashboard.MatchesAtlas(layer, atlas) ||
            CommunityDashboard.MatchesAtlas(layer, atlas with { Version = "v2" }) ||
            CommunityDashboard.MatchesAtlas(layer with { Points = [[9999, 4]] }, atlas))
            throw new Exception("Layer atlas mismatch");
        if (CommunityDashboard.Selected(next.View.Value, state).Single().Points[0][0] != 3)
            throw new Exception("Updated layer selection");

        void Reject(CommunityInstall row, CommunityProgram candidate)
        {
            try { CommunityLayerUpdate.Validate(current, first, row, candidate); }
            catch (DataError e) when (e.Key == "community.permission") { return; }
            throw new Exception("Unexpected layer update");
        }
        Reject(target with { Source = "hub" }, next);
        Reject(target with { Item = target.Item with { Id = "other.map" } }, next);
        Reject(target with { Item = target.Item with { Version = "1" } }, next);
        Reject(target, Parse(json.Replace("false", "true")));
        Reject(target, Parse(json.Replace("ore", "gold")));
        Reject(target, Parse(json.Replace("felis", "sprout-valley")));
        Reject(target, next with { Capabilities = [.. next.Capabilities, "task.mail"] });
        Reject(target, next with { Plans = [JsonElement.Parse("{}")] });
        Reject(target, next with { Actions = new() { ["mail"] = JsonElement.Parse("{}") } });
    }
}
