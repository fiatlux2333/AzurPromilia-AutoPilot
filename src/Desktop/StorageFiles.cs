using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal static class StorageFiles
{
    internal sealed record Item(string Path, long Bytes, DateTime CreatedUtc, DateTime WrittenUtc, string Hash);

    // Use the same relative names for storage accounting and export. Never follow links out of the data root.
    internal static IEnumerable<(FileInfo File, string Name)> DataFiles(string root, Action<string> skip, CancellationToken cancel)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(root));
        while (pending.TryPop(out var folder))
        {
            cancel.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            try
            {
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skip(Path.GetRelativePath(root, folder.FullName));
                    continue;
                }
                entries = folder.GetFileSystemInfos();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (folder.Parent == null || folder.FullName.Equals(root, StringComparison.OrdinalIgnoreCase)) throw;
                skip(Path.GetRelativePath(root, folder.FullName));
                continue;
            }
            foreach (var item in entries)
            {
                cancel.ThrowIfCancellationRequested();
                string name = Path.GetRelativePath(root, item.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) skip(name);
                else if (item is DirectoryInfo child) pending.Push(child);
                else yield return ((FileInfo)item, name);
            }
        }
    }

    internal static bool BaseMap(string path, string extension)
    {
        string local = path.StartsWith("ja-jp/", StringComparison.Ordinal) ? path[6..] : path;
        if (local.StartsWith("workshop/", StringComparison.Ordinal)) return local.EndsWith("/atlas.png", StringComparison.Ordinal);
        return (local.StartsWith("maps/", StringComparison.Ordinal) || local.StartsWith("data/maps/", StringComparison.Ordinal) ||
            local.StartsWith("cache/tiles/", StringComparison.Ordinal)) &&
            extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".tif" or ".tiff";
    }

    internal static bool JournalFile(string path) => path is "records/runs.sqlite3" or "records/runs.sqlite3-wal" or
        "records/runs.sqlite3-shm" or "records/runs.sqlite3-journal";

    internal static async Task<object> ExportAsync(string root, RunJournal journal, string destination, CancellationToken cancel)
    {
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new DataError("storage.zipOnly");
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".apap-{Guid.NewGuid():N}.tmp");
        string database = Path.Combine(Path.GetTempPath(), $"apap-{Guid.NewGuid():N}.sqlite3");
        var skipped = new List<string>();
        int count = 0;
        try
        {
            await journal.BackupAsync(database, cancel).ConfigureAwait(false);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var snapshot = File.OpenRead(database))
                    await Add(snapshot, "records/runs.sqlite3", File.GetLastWriteTime(database)).ConfigureAwait(false);
                var buffer = new byte[1024 * 1024];
                foreach (var (file, name) in DataFiles(root, skipped.Add, cancel))
                {
                    string path = name.ToLowerInvariant();
                    if (NotificationStore.Private(file.Name)) continue;
                    if (path == ".workbench.lock" || JournalFile(path) || BaseMap(path, file.Extension.ToLowerInvariant())) continue;
                    if (file.Length == 0 && path.StartsWith("webview2/", StringComparison.Ordinal) &&
                        path.EndsWith("/lock", StringComparison.Ordinal)) continue;
                    // A byte-range lock may allow Open but fail halfway through a read. A ZIP
                    // in create mode cannot remove an incomplete entry, so stage one file first.
                    using var spill = file.Length > buffer.Length
                        ? new FileStream(database + ".buffer", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                            4096, FileOptions.Asynchronous | FileOptions.DeleteOnClose)
                        : null;
                    if (!await ReadForExport(file, buffer, spill, cancel).ConfigureAwait(false))
                    {
                        skipped.Add(name);
                        continue;
                    }
                    if (spill != null)
                    {
                        spill.Position = 0;
                        await Add(spill, name, file.LastWriteTime).ConfigureAwait(false);
                    }
                    else
                    {
                        using var data = new MemoryStream(buffer, 0, (int)file.Length, writable: false);
                        await Add(data, name, file.LastWriteTime).ConfigureAwait(false);
                    }
                }
                if (skipped.Count > 0)
                {
                    using var report = new StreamWriter(zip.CreateEntry("skipped-files.txt").Open());
                    foreach (string name in skipped) report.WriteLine(name);
                }

                async Task Add(Stream input, string name, DateTime modified)
                {
                    var entry = zip.CreateEntry("APAP-NEXT/" + name, CompressionLevel.Fastest);
                    if (modified.Year is >= 1980 and <= 2107) entry.LastWriteTime = modified;
                    using var output = entry.Open();
                    await input.CopyToAsync(output, cancel).ConfigureAwait(false);
                    count++;
                }
            }
            cancel.ThrowIfCancellationRequested();
            long bytes = new FileInfo(temp).Length;
            File.Move(temp, destination, overwrite: true);
            return new { path = destination, count, bytes, skipped = skipped.Count };
        }
        finally
        {
            File.Delete(database);
            File.Delete(temp);
        }
    }

    // Only source failures are skippable. A full staging or destination disk must fail the export.
    private static async Task<bool> ReadForExport(FileInfo file, byte[] buffer, FileStream? spill, CancellationToken cancel)
    {
        FileStream input;
        try { input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        using (input)
        {
            long remaining = file.Length;
            while (remaining > 0)
            {
                var chunk = buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length));
                try { await input.ReadExactlyAsync(chunk, cancel).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
                if (spill != null) await spill.WriteAsync(chunk, cancel).ConfigureAwait(false);
                remaining -= chunk.Length;
            }
        }
        return true;
    }

    // Only published, host-named cache entries. Never recurse or infer ownership from an extension.
    internal static bool ToolCacheFile(string name) => Regex.IsMatch(name, @"\Aapap-[0-9a-f]{32}\.cache\z");

    internal static HashSet<Item> Preview(string root, string scope, DateTimeOffset cutoff, string currentSession,
        CancellationToken cancel, HashSet<string>? evidence = null, Action? unverified = null)
    {
        var files = new HashSet<Item>();
        Visit(root, scope, cutoff, currentSession, cancel, item => files.Add(item), evidence: evidence, unverified: unverified);
        return files;
    }

    internal static (int Count, long Bytes) Remove(string root, string scope, DateTimeOffset cutoff, string currentSession,
        HashSet<Item> expected, CancellationToken cancel)
    {
        int count = 0;
        long bytes = 0;
        // Re-enumerate from the shared root. A preview never supplies a path to delete.
        Visit(root, scope, cutoff, currentSession, cancel, item =>
        {
            if (!expected.Contains(item)) return;
            File.Delete(item.Path);
            count++;
            bytes += item.Bytes;
        }, expected.ToDictionary(x => x.Path, StringComparer.Ordinal), expected.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return (count, bytes);
    }

    private static void Visit(string root, string scope, DateTimeOffset cutoff, string currentSession,
        CancellationToken cancel, Action<Item> visit, Dictionary<string, Item>? expected = null,
        HashSet<string>? evidence = null, Action? unverified = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (!LogRetention.ValidSession(currentSession)) return;
        string[] folders = scope switch
        {
            "logs" => ["records/logs", "diagnostics"],
            "exports" => ["records/exports"],
            "shots" => ["screenshots"],
            "eggImages" => ["eggs"],
            "eggJaImages" => ["ja-JP/eggs"],
            "toolCache" => ["cache"],
            "cache" => AtlasDownload.TileFolders.ToArray(),
            _ => []
        };
        foreach (string folder in folders)
        {
            try
            {
                var directory = new DirectoryInfo(Path.Combine(root, folder));
                if (!Regular(directory, unverified)) continue;

                var entries = scope == "cache"
                    ? AtlasDownload.CompletedTiles(root, directory, cutoff.UtcDateTime, cancel, unverified)
                    : directory.EnumerateFiles();
                foreach (var file in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        bool allowed = scope switch
                        {
                            "cache" => true,
                            "eggImages" or "eggJaImages" => evidence?.Contains(file.FullName) == true,
                            "toolCache" => ToolCacheFile(file.Name),
                            _ => Allowed(folder, file.Name, file.LastWriteTimeUtc, currentSession)
                        };
                        if (!allowed) continue;
                        if (file.LastWriteTimeUtc >= cutoff.UtcDateTime || !Regular(file, unverified)) continue;

                        // Deny readers and writers through confirmation; allow deletion while the stream is still open.
                        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Delete);
                        var handle = stream.SafeFileHandle;
                        var written = File.GetLastWriteTimeUtc(handle);
                        if (written >= cutoff.UtcDateTime || written != file.LastWriteTimeUtc) continue;
                        var created = File.GetCreationTimeUtc(handle);
                        long bytes = stream.Length;
                        if (expected != null && (!expected.TryGetValue(file.FullName, out var previous) ||
                            previous.Bytes != bytes || previous.CreatedUtc != created || previous.WrittenUtc != written)) continue;
                        var hash = SHA256.HashDataAsync(stream, cancel).AsTask().GetAwaiter().GetResult();
                        cancel.ThrowIfCancellationRequested();
                        if (Regular(file, unverified) && file.Length == bytes && file.LastWriteTimeUtc == written && file.CreationTimeUtc == created)
                            visit(new(file.FullName, bytes, created, written, Convert.ToHexString(hash)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unverified?.Invoke(); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unverified?.Invoke(); }
        }
    }

    internal static bool Regular(FileSystemInfo entry, Action? unverified = null)
    {
        entry.Refresh();
        if (!entry.Exists)
        {
            // Exists suppresses access and I/O errors. Probe only to surface the error, never to authorize deletion.
            if (unverified == null) return false;
            try { _ = File.GetAttributes(entry.FullName); }
            catch (Exception ex) when (entry is DirectoryInfo && (ex is FileNotFoundException or DirectoryNotFoundException))
            {
                return false;
            }
            unverified();
            return false;
        }
        if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System |
            FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Offline)) != 0) return false;
        for (var parent = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent;
             parent != null; parent = parent.Parent)
            if (File.GetAttributes(parent.FullName).HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    private static bool Allowed(string folder, string name, DateTime writtenUtc, string currentSession)
    {
        switch (folder)
        {
            case "records/logs": return Previous("run-");
            case "diagnostics": return Previous("events-");
            case "records/exports": return name.EndsWith(".zip", StringComparison.Ordinal) && Previous("F11-");
            case "screenshots":
                return Regex.IsMatch(name, @"\AAPAP_[0-9]{8}_[0-9]{6}_[0-9]{3}_[1-9][0-9]{0,4}x[1-9][0-9]{0,4}\.png\z") &&
                    DateTime.TryParseExact(name.AsSpan(5, 19), "yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            default: return false;
        }

        bool Previous(string prefix) => LogRetention.Identify(prefix, name, writtenUtc, includeMarker: true) is { } session &&
            !session.Id.Equals(currentSession, StringComparison.OrdinalIgnoreCase);
    }
}
