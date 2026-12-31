namespace Apap.Core;

public sealed record DiscoveryMeasurement(Discovery Item, int Quality, DiscoveryProof? Proof);
public sealed record DiscoveryContext(Discovery Item, long? RunId, string RouteName, string? Track,
    string[]? Aliases = null);

public sealed partial class RunJournal
{
    private long _revision;
    public long DiscoveryRevision => Volatile.Read(ref _revision);

    public Dictionary<long, string> BatchMaps(long batch, string plugin)
    {
        using var db = Open();
        using var cmd = Query(db, "SELECT id,map_id FROM runs WHERE batch=$0 AND plugin=$1 AND status<>'task.running'", batch, plugin);
        using var rows = cmd.ExecuteReader();
        var maps = new Dictionary<long, string>();
        while (rows.Read()) maps.Add(rows.GetInt64(0), rows.GetString(1));
        return maps;
    }

    /// <summary>Attempts whose id lies in (after, through], oldest first.</summary>
    public List<(long Batch, int Slot, string MapId, string Status, DateTimeOffset Started)> RunsBetween(string plugin, long after, long through)
    {
        using var db = Open();
        using var cmd = Query(db, "SELECT batch,slot,map_id,status,started FROM runs WHERE plugin=$0 AND id>$1 AND id<=$2 ORDER BY id",
            plugin, after, through);
        using var rows = cmd.ExecuteReader();
        var runs = new List<(long, int, string, string, DateTimeOffset)>();
        while (rows.Read()) runs.Add((rows.GetInt64(0), rows.GetInt32(1), rows.GetString(2), rows.GetString(3), Local(rows.GetInt64(4))));
        return runs;
    }

    // Preserve both original observations. Reviewing the hint or rejecting its
    // anchor makes the hint visible again. Removing either run cascades the link.
    public async Task MatchDiscoveriesAsync(IReadOnlyDictionary<long, long> matches,
        IReadOnlyList<DiscoveryMeasurement> refinements, CancellationToken cancel)
    {
        if (matches.Count == 0 && refinements.Count == 0) return;
        await EnqueueAsync(db =>
        {
            using var tx = db.BeginTransaction();
            var unavailable = new HashSet<long>();
            foreach (var fix in refinements)
            {
                if (cancel.IsCancellationRequested) return;
                var d = fix.Item;
                // A map-wide classification may change without changing measurement quality.
                using var update = Query(db, """
                    UPDATE discoveries SET kind=$0,x=$1,y=$2,note=$3 WHERE id=$4 AND map=$5 AND origin=$6
                    AND NOT EXISTS (SELECT 1 FROM discovery_review WHERE id=$4)
                    AND EXISTS (SELECT 1 FROM discovery_proof WHERE id=$4 AND track=$7)
                    AND EXISTS (SELECT 1 FROM discovery_quality WHERE id=$4
                        AND (rank<$8 OR (rank=$8 AND discoveries.kind<>$0)))
                    """, d.Kind, d.Position.X, d.Position.Y, d.Detail, d.Id, d.MapId, d.Source, fix.Proof!.Track, fix.Quality);
                update.Transaction = tx;
                if (update.ExecuteNonQuery() != 1) { unavailable.Add(d.Id); continue; }
                using var proof = Query(db, """
                    UPDATE discovery_quality SET rank=$1 WHERE id=$0;
                    UPDATE discovery_proof SET proof=$2 WHERE id=$0;
                    """, d.Id, fix.Quality, System.Text.Json.JsonSerializer.Serialize(fix.Proof));
                proof.Transaction = tx;
                proof.ExecuteNonQuery();
            }
            foreach (var (hint, anchor) in matches)
            {
                if (cancel.IsCancellationRequested) return;
                if (unavailable.Contains(anchor)) continue;
                using var link = Query(db, """
                    INSERT OR IGNORE INTO discovery_matches(hint,anchor)
                    SELECT a.id,b.id FROM discoveries a JOIN discoveries b ON a.map=b.map
                    WHERE a.id=$0 AND b.id=$1 AND a.id<>b.id
                    """, hint, anchor);
                link.Transaction = tx;
                link.ExecuteNonQuery();
            }
            tx.Commit();
            Interlocked.Increment(ref _revision);
        }, cancel).ConfigureAwait(false);
        await FlushAsync(cancel).ConfigureAwait(false);
    }

    // A repeated review needs the original members too. Normal reads still
    // hide linked rows unless a manual review has restored their visibility.
    public IEnumerable<DiscoveryMeasurement> ReadDiscoveries(long? batch = null,
        (string Confirmed, string Hint)? replayKinds = null)
    {
        using var db = Open();
        foreach (var row in ReadMeasurements(db, null, batch, replayKinds)) yield return row;
    }

    private static IEnumerable<DiscoveryMeasurement> ReadMeasurements(Microsoft.Data.Sqlite.SqliteConnection db,
        Microsoft.Data.Sqlite.SqliteTransaction? transaction, long? batch, (string Confirmed, string Hint)? replayKinds,
        long from = long.MinValue, long until = long.MaxValue, string? profile = null, string? archive = null,
        bool unassigned = false, HashSet<long>? missed = null)
    {
        var finds = new Dictionary<string, (bool Caught, string Image, bool Unlocated)>(StringComparer.Ordinal);
        using var lines = Query(db, "SELECT scope,line,id,state,image,x,y FROM line_events WHERE kind=$0", Found);
        lines.Transaction = transaction;
        using (var rows = lines.ExecuteReader())
            while (rows.Read())
                finds[MarkOrigin(rows.GetString(0), rows.GetString(1), rows.GetInt64(2))] =
                    (rows.GetString(3) == Caught, rows.GetString(4), rows.IsDBNull(5) || rows.IsDBNull(6));
        using var cmd = Query(db, """
            SELECT d.id,d.time,d.kind,d.x,d.y,d.map,d.origin,d.note,COALESCE(q.rank,0),p.proof,v.state,r.plugin,o.missed FROM discoveries d
            LEFT JOIN runs r ON r.id=CAST(substr(d.origin,instr(d.origin,':')+1) AS INTEGER)
              AND instr(d.origin,':')>0 AND (r.map_id=d.map OR r.map_id='')
              AND substr(d.origin,instr(d.origin,':')+1)=CAST(r.id AS TEXT)
            LEFT JOIN archive_owners o ON o.id=d.id
            LEFT JOIN discovery_quality q ON q.id=d.id LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN discovery_review v ON v.id=d.id
            LEFT JOIN discovery_matches m ON m.hint=d.id
            LEFT JOIN discovery_review a ON a.id=m.anchor
            WHERE ($0 IS NULL OR r.batch=$0) AND d.time >= $3 AND d.time < $4
              AND ($5 IS NULL OR ($7 AND coalesce(r.profile,o.profile) IS NULL) OR
                 (NOT $7 AND coalesce(r.profile,o.profile)=$5 AND coalesce(r.archive_name,o.name)=$6))
              AND (m.hint IS NULL OR v.id IS NOT NULL OR a.state='falsePositive' OR d.kind IN ($1,$2))
            ORDER BY COALESCE(q.rank,0) DESC,d.id
            """, batch, replayKinds?.Confirmed, replayKinds?.Hint, from, until, profile, archive, unassigned);
        cmd.Transaction = transaction;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = new Discovery(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2),
                new(r.GetDouble(3), r.GetDouble(4)), r.GetString(5), r.GetString(6), r.GetString(7),
                r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? "" : r.GetString(11));
            var proof = r.IsDBNull(9) ? null : DiscoveryProof.Decode(r.GetString(9));
            if (finds.TryGetValue(d.Source, out var found))
                d = d with { Review = d.Review ?? (found.Caught ? Caught : null),
                    SceneImage = found.Image, Unlocated = found.Unlocated };
            else if (proof?.SceneImage != null) d = d with { SceneImage = proof.SceneImage };
            if (!r.IsDBNull(12) && r.GetBoolean(12)) missed?.Add(d.Id);
            yield return new(d, r.GetInt32(8), proof);
        }
    }

    public bool ReviewDiscovery(long id, string map, string state)
    {
        if (state is not ("" or "falsePositive" or "caught")) return false;
        using var db = Open();
        using var cmd = Query(db, """
            INSERT INTO discovery_review(id,state)
            SELECT id,$2 FROM discoveries WHERE id=$0 AND map=$1
              AND kind IN ('discovery.special','discovery.egg','discovery.suspectSpecial','discovery.suspectEgg')
            ON CONFLICT(id) DO UPDATE SET state=excluded.state
            """, id, map, state);
        if (cmd.ExecuteNonQuery() != 1) return false;
        Interlocked.Increment(ref _revision);
        return true;
    }

    public DiscoveryContext? LookupDiscovery(Discovery item, long run)
    {
        using var db = Open();
        using var query = Query(db, """
            SELECT p.track, r.label, p.proof FROM discoveries d
            LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN runs r ON r.id=$2 AND (r.map_id=d.map OR r.map_id='')
            WHERE d.id=$0 AND d.map=$1 AND d.origin=$3
            """, item.Id, item.MapId, run, item.Source);
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new(item, run, row.IsDBNull(1) ? "" : row.GetString(1), row.IsDBNull(0) ? null : row.GetString(0),
            row.IsDBNull(2) ? null : DiscoveryProof.Decode(row.GetString(2))?.Aliases);
    }
}
