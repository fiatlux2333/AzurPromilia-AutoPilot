using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private volatile CommunityLayer[] _communityLayers = [];

    // Only on profile or package changes. Never read archives or user state in the drawing loop.
    private void LoadCommunityLayers(CommunityShelf? shelf = null)
    {
        var layers = new List<CommunityLayer>();
        try
        {
            if (shelf == null)
            {
                string root = ProfileFile(_root, IsJapanese, "community-v1");
                CheckToolDirectory(root);
                shelf = new CommunityShelf(root);
            }
            foreach (var item in shelf.Enabled("map.layer"))
            {
                try
                {
                    var row = shelf.Find(item.Source, item.Item.Digest, true);
                    var tool = ToolDirectory(_root, IsJapanese, "community-" + row.Source, row.Item.Id, community: true);
                    var directory = Path.Combine(tool, "state");
                    CheckToolDirectory(directory);
                    string path = Path.Combine(directory, row.Item.Digest + ".json");
                    if (!File.Exists(path) || PackFiles.ReadStateVersion(tool) != 1) continue;
                    var (verified, program) = InspectCommunity(shelf.Read(row), row.Source == "hub");
                    VerifyCommunity(verified, row.Item);
                    var view = program.View ?? throw new DataError("community.schema");
                    var state = JsonElement.Parse(CommunityArchive.Read(path), new JsonDocumentOptions
                        { AllowDuplicateProperties = false, MaxDepth = 8 });
                    CommunityDashboard.ValidateState(view, state, null);
                    layers.AddRange(CommunityDashboard.Selected(view, state));
                }
                catch (Exception error) when (error is not OutOfMemoryException) { NoteFault(error, "community"); }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { NoteFault(error, "community"); }
        _communityLayers = layers.ToArray();
    }
}
