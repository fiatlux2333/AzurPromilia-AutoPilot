using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    // Called under _changes after checking the active package and state format.
    private void ApplyLayerUpdate(CommunityShelf shelf, CommunityInstall row, CommunityProgram program,
        string tool, JsonElement body)
    {
        CommunityArchive.Exact(body, "action", "source", "digest", "targetDigest");
        var target = shelf.Find(row.Source, ReadString(body, "targetDigest"));
        if (shelf.Blocked(row) || shelf.Blocked(target)) throw new DataError("community.disabled");
        var (item, next) = InspectCommunity(shelf.Read(target), target.Source == "hub");
        VerifyCommunity(item, target.Item);
        try { CommunityLayerUpdate.Validate(row, program, target, next); }
        catch (DataError error) { throw new DataError("community.layerMismatch", error); }
        var maps = _library.Atlases();
        foreach (var entry in next.View!.Value.GetProperty("layers").EnumerateArray())
        {
            var layer = entry.Deserialize<CommunityLayer>(JsonSerializerOptions.Web)!;
            if (!maps.Any(m => m.HasImage && CommunityDashboard.MatchesAtlas(layer, m)))
                throw new DataError("community.layerAtlas");
        }

        string directory = Path.Combine(tool, "state");
        CheckToolDirectory(directory);
        string destination = Path.Combine(directory, item.Digest + ".json");
        string current = Path.Combine(directory, row.Item.Digest + ".json");
        bool exists = File.Exists(destination);
        if (exists || File.Exists(current))
        {
            string state = File.ReadAllText(exists ? destination : current);
            CommunityDashboard.ValidateState(next.View!.Value, JsonElement.Parse(state,
                new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 }), null);
            if (!exists) JsonFile.SaveSerialized(destination, state, null);
        }
        shelf.Select(target, true);
    }
}
