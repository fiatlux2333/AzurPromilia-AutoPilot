using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public static class CommunityLayerUpdate
{
    // Both programs have passed CommunityProgram.Parse, including exact field and permission checks.
    public static void Validate(CommunityInstall current, CommunityProgram program,
        CommunityInstall target, CommunityProgram next)
    {
        if (!current.Enabled || current.Source != target.Source || current.Item.Id != target.Item.Id ||
            current.Item.Version == target.Item.Version || current.Item.Digest == target.Item.Digest ||
            !program.Capabilities.ToHashSet().SetEquals(next.Capabilities))
            throw new DataError("community.permission");

        var before = Dashboard(program);
        var after = Dashboard(next);
        var layers = before.GetProperty("layers");
        var updated = after.GetProperty("layers");
        if (!JsonElement.DeepEquals(before.GetProperty("tabs"), after.GetProperty("tabs")) ||
            layers.GetArrayLength() != updated.GetArrayLength())
            throw new DataError("community.permission");

        for (int i = 0; i < layers.GetArrayLength(); i++)
        {
            foreach (var field in layers[i].EnumerateObject())
            {
                if (field.Name is "points" or "color" or "kind" or "mapVersion") continue;
                if (!JsonElement.DeepEquals(field.Value, updated[i].GetProperty(field.Name)))
                    throw new DataError("community.permission");
            }
        }
    }

    private static JsonElement Dashboard(CommunityProgram program)
    {
        if (program.SchemaVersion != 2 || program.Actions.Count != 0 || program.Plans != null ||
            program.Presets || !program.Capabilities.Contains("map.layer") || program.View is not { } view ||
            view.GetProperty("source").GetString() != "dashboard")
            throw new DataError("community.permission");
        return view;
    }
}
