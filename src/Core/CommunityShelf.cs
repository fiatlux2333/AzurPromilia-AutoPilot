using System.Text.Json;

namespace Apap.Core;

public sealed record CommunityItem(string Id, string Version, string Title, string Author, string Description,
    string Digest, string ManifestDigest, string[] Capabilities, string MinHost);
public sealed record CommunityBlock(string Id, string Version, string Digest);
public sealed record CommunityCatalog(CommunityItem[] Packages, CommunityBlock[] Blocked);
public sealed record CommunityInstall(string Source, CommunityItem Item, bool Enabled = false);

// Serialized by the workbench change gate. A new download never switches the active version.
public sealed class CommunityShelf(string root)
{
    private sealed record Index(CommunityInstall[] Installed, CommunityCatalog Catalog);
    private string IndexFile => Path.Combine(root, "index.json");
    private Index _index = File.Exists(Path.Combine(root, "index.json"))
        ? JsonFile.Read<Index>(Path.Combine(root, "index.json")) : new([], new([], []));

    public CommunityItem[] Available => _index.Catalog.Packages;
    public bool Blocked(CommunityInstall row) => _index.Catalog.Blocked.Any(b =>
        b.Digest == row.Item.Digest || row.Source == "hub" && b.Id == row.Item.Id && b.Version == row.Item.Version);

    public object List() => new
    {
        Installed = _index.Installed.Select(row => new { row.Source, row.Item, row.Enabled, Blocked = Blocked(row) }),
        Available
    };

    public CommunityInstall Find(string source, string digest, bool requireEnabled = false)
    {
        var row = _index.Installed.SingleOrDefault(i => i.Source == source && i.Item.Digest == digest);
        if (row == null || !PackFiles.IsHash(digest) || source is not ("local" or "hub") ||
            !CommunityArchive.ValidId(row.Item.Id) || !CommunityArchive.ValidVersion(row.Item.Version))
            throw new DataError("pack.missing");
        if (requireEnabled && (!row.Enabled || Blocked(row))) throw new DataError("community.disabled");
        return row;
    }

    private void Save(Index next)
    {
        JsonFile.Save(IndexFile, next);
        _index = next;
    }

    public void Refresh(CommunityCatalog value)
    {
        static bool Valid(CommunityItem? item) => item != null && CommunityArchive.ValidId(item.Id) &&
            CommunityArchive.ValidVersion(item.Version) && CommunityArchive.ValidVersion(item.MinHost) &&
            item.MinHost != "0.0.0" && CommunityArchive.Label(item.Title) && CommunityArchive.Label(item.Author) &&
            CommunityArchive.Label(item.Description, 500) && PackFiles.IsHash(item.Digest) &&
            PackFiles.IsHash(item.ManifestDigest) && item.Capabilities is { Length: <= 9 } && item.Capabilities.Distinct().Count() == item.Capabilities.Length
            && item.Capabilities.All(c => c is "scene.read" or "nav.read" or "task.patrol" or "nav.goto" or "task.read"
                or "task.daily" or "task.mail" or "codex.read" or "state.write");
        if (value.Packages == null || value.Blocked == null || !value.Packages.All(Valid) ||
            value.Packages.DistinctBy(i => i.Id).Count() != value.Packages.Length ||
            value.Packages.DistinctBy(i => i.Digest).Count() != value.Packages.Length ||
            value.Blocked.Any(b => b == null || !CommunityArchive.ValidId(b.Id) ||
                !CommunityArchive.ValidVersion(b.Version) || !PackFiles.IsHash(b.Digest)))
            throw new DataError("community.schema");
        // Never clear a known block on an older or incomplete response.
        var blocks = _index.Catalog.Blocked.Union(value.Blocked).ToArray();
        var rows = _index.Installed.Select(i => blocks.Any(b => b.Digest == i.Item.Digest ||
            i.Source == "hub" && i.Item.Id == b.Id && i.Item.Version == b.Version) ? i with { Enabled = false } : i);
        Save(new(rows.ToArray(), new(value.Packages, blocks)));
    }

    private string Zip(string digest) => Path.Combine(root, digest + ".zip");

    public byte[] Read(CommunityInstall row)
    {
        if (!PackFiles.IsHash(row.Item.Digest)) throw new DataError("community.digest");
        var bytes = CommunityArchive.Read(Zip(row.Item.Digest));
        if (CommunityArchive.Hash(bytes) != row.Item.Digest) throw new DataError("community.digest");
        return bytes;
    }

    public void Install(string source, CommunityItem item, byte[] data)
    {
        if (source is not ("local" or "hub") || item.Digest != CommunityArchive.Hash(data))
            throw new DataError("community.digest");
        var row = new CommunityInstall(source, item);
        if (Blocked(row)) throw new DataError("community.disabled");
        var old = _index.Installed.SingleOrDefault(i => i.Source == source && i.Item.Id == item.Id &&
            i.Item.Version == item.Version);
        if (old != null && old.Item.Digest != item.Digest) throw new DataError("community.conflict");
        Directory.CreateDirectory(root);
        var file = Zip(item.Digest);
        if (!File.Exists(file) || PackFiles.Digest(file) != item.Digest)
        {
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, data);
                File.Move(tmp, file, true);
            }
            finally { File.Delete(tmp); }
        }
        if (old == null) Save(_index with { Installed = [.. _index.Installed, row] });
    }

    public void Select(CommunityInstall row, bool enable)
    {
        if (enable && Blocked(row)) throw new DataError("community.disabled");
        var next = _index.Installed.Select(i => i == row ? i with { Enabled = enable }
            : enable && i.Source == row.Source && i.Item.Id == row.Item.Id ? i with { Enabled = false } : i);
        Save(_index with { Installed = next.ToArray() });
    }

    public void Remove(CommunityInstall row)
    {
        var keep = _index.Installed.Where(i => i != row).ToArray();
        Save(_index with { Installed = keep });
        if (keep.All(i => i.Item.Digest != row.Item.Digest)) File.Delete(Zip(row.Item.Digest));
    }
}
