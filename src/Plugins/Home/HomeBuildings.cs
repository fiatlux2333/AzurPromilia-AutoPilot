using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Home;

// Created for a single execution. Positions are scroll counts from the top, never absolute screen clicks.
public sealed partial class HomeBuildings
{
    private readonly Dictionary<(string Kind, int Number), int> _positions = [];
    private readonly Dictionary<int, int> _cells = [];
    private readonly Dictionary<int, DateTimeOffset> _covered = [];
    private int _scrolls;
    private string? _anchor;
    private int _anchorY, _stalled;
    private int _topAttempts;
    private bool _retraced;
    internal bool CanReturnToTop() => ++_topAttempts <= 4;

    internal bool Retrace()
    {
        bool retry = !_retraced;
        Clear();
        _retraced = true;
        return retry;
    }

    private string? _bottom;
    private long _scanFrame = -1;
    internal bool NewScanFrame(long frame)
    {
        if (frame == _scanFrame) return false;
        _scanFrame = frame;
        return true;
    }

    public bool Complete { get; private set; }
    internal void ObservePosition(string row, int y, int tolerance)
    {
        if (_anchor == row && Math.Abs(y - _anchorY) <= tolerance)
        {
            _stalled++;
            return;
        }
        if (_anchor != null) _scrolls++;
        _anchor = row;
        _anchorY = y;
        _stalled = 0;
    }

    public void Restore(HomeIndex index, DateTimeOffset now)
    {
        Clear();
        if (index.SmeltCandidates != null && (now < index.SmeltVerified || now - index.SmeltVerified >= TimeSpan.FromHours(6))) return;
        if (index.Buildings is not { Length: <= 1600 } saved || now < index.BuildingsChecked ||
            now - index.BuildingsChecked >= TimeSpan.FromHours(6) || saved.Any(b => !Valid(b) ||
                b.LastSeen is { } seen && (seen > now || now - seen >= TimeSpan.FromHours(6)))) return;
        foreach (var b in saved)
        {
            _positions.TryAdd((b.Kind, b.Number), b.Scroll);
            if (b.LastSeen is { } seen) _covered[b.Number] = seen;
        }
        Complete = true;
    }

    private static bool Valid(BuildingPosition? b) => b is { Number: >= 1 and <= 400, Scroll: >= 0 and <= 36 } && Known(b.Kind);
    private static bool Known(string kind) => kind is "mill" or "hatch" or "furnace" or "foundry" or "bench" or "studio" or "pot" or "kitchen" or "spinner" or "weaver";

    // A covered cell still has a number derived from its row. Never replace a positive reading
    // or promote an ambiguous old candidate. A new scroll observation wins over an old offset.
    private void KeepCovered(HomeIndex previous, DateTimeOffset now)
    {
        if (previous.Buildings is not { Length: <= 1600 } saved || now < previous.BuildingsChecked) return;
        var seen = _positions.Keys.Select(k => k.Number).ToHashSet();
        foreach (var group in saved.Where(Valid).GroupBy(b => b.Number))
        {
            if (seen.Contains(group.Key) || group.Count() != 1) continue;
            var b = group.First();
            var lastSeen = b.LastSeen ?? previous.BuildingsChecked;
            // A title read can be hours newer than the list. Only carry it forward
            // for a cell located again on this scan, never from the old scroll alone.
            if (b.Kind is "furnace" or "foundry" && previous.SmeltCandidates != null &&
                previous.SmeltVerified > lastSeen && _cells.ContainsKey(b.Number))
                lastSeen = previous.SmeltVerified;
            if (lastSeen > now || now - lastSeen >= TimeSpan.FromHours(6)) continue;
            int scroll = _cells.GetValueOrDefault(b.Number, b.Scroll);
            _positions[(b.Kind, b.Number)] = scroll;
            _covered[b.Number] = lastSeen;
        }
    }

    private static string Signature(IEnumerable<(string Kind, int Number)> units) => string.Join(",", units.OrderBy(u => u.Number).ThenBy(u => u.Kind, StringComparer.Ordinal)
        .Select(u => $"{u.Kind}.{u.Number}"));

    private void ReplaceSmelters((string Kind, int Number)[] verified)
    {
        var offsets = Smelters.GroupBy(u => u.Number).ToDictionary(g => g.Key, g => g.Min(u => _positions[u]));
        foreach (var key in Smelters.ToArray()) _positions.Remove(key);
        foreach (var key in verified) _positions[key] = offsets.TryGetValue(key.Number, out int scroll) ? scroll : _cells[key.Number];
    }

    public HomeIndex Save(HomeIndex previous, DateTimeOffset now)
    {
        if (!Complete) return previous;
        KeepCovered(previous, now);
        if (previous.SmeltCandidates == Signature(Smelters) && now >= previous.SmeltVerified &&
            now - previous.SmeltVerified < TimeSpan.FromHours(6))
        {
            var verified = (previous.Buildings ?? []).Where(b => Valid(b) && b.Kind is "furnace" or "foundry")
                .Select(b => (b.Kind, b.Number)).ToArray();
            if (verified.Length > 0 && SmeltPlan.Conflicts(verified).Length == 0 &&
                verified.All(v => _positions.ContainsKey(v)))
            {
                ReplaceSmelters(verified);
                return Snapshot(previous, now);
            }
        }
        return Snapshot(previous with { SmeltCandidates = null, SmeltVerified = default }, now);
    }

    public HomeIndex ConfirmSmelters(HomeIndex previous, (string Kind, int Number)[] verified, DateTimeOffset now)
    {
        if (!Complete || !CanConfirm(verified)) return previous;
        string candidates = Signature(Smelters.Union(verified));
        ReplaceSmelters(verified);
        foreach (var unit in verified) _covered.Remove(unit.Number);
        return Snapshot(previous with { SmeltCandidates = candidates, SmeltVerified = now }, previous.BuildingsChecked);
    }

    // One readable furnace among several candidates cannot establish which four orders it owns.
    public bool CanConfirm((string Kind, int Number)[] verified) => verified.Length > 0 &&
        SmeltPlan.Conflicts(verified).Length == 0 && verified.All(v => Smelters.Any(u => u.Number == v.Number) || Unidentified(v.Number)) &&
        (Smelters.Count(u => u.Kind == "furnace") < 2 || verified.Count(u => u.Kind == "furnace") == 2);

    private bool Unidentified(int number) => _cells.ContainsKey(number) && !_positions.Keys.Any(k => k.Number == number);

    // An alarm supplies a number, not a type or order offset. Verify hidden peers
    // together so the second furnace cannot silently inherit the first four orders.
    internal int[] SmeltProbes(int[] visits)
    {
        var missing = visits.Where(Unidentified).ToArray();
        return missing.Length == 0 ? SmeltPlan.Conflicts(Smelters) :
            Smelters.Select(u => u.Number).Union(missing).Order().ToArray();
    }

    internal int ProbeScroll(int number) => _cells.TryGetValue(number, out int scroll) ? scroll :
        Smelters.Where(s => s.Number == number).Select(s => _positions[s]).FirstOrDefault();

    private HomeIndex Snapshot(HomeIndex previous, DateTimeOffset now) => previous with
    {
        BuildingsChecked = now,
        Buildings = _positions.Select(p => new BuildingPosition(p.Key.Kind, p.Key.Number, p.Value,
            _covered.TryGetValue(p.Key.Number, out var seen) ? seen : null)).ToArray()
    };

    public void Clear()
    {
        Complete = false;
        _scrolls = 0;
        _anchor = null;
        _topAttempts = 0;
        _retraced = false;
        _stalled = 0;
        _bottom = null;
        _scanFrame = -1;
        _positions.Clear();
        _cells.Clear();
        _covered.Clear();
    }

    public int[] Numbers(string kind) => _positions.Keys.Where(k => k.Kind == kind).Select(k => k.Number).Order().ToArray();
    internal bool Contains(string kind, int number) => _positions.ContainsKey((kind, number));
    public int Scroll(string kind, int number) => _positions.GetValueOrDefault((kind, number));
    public IEnumerable<(string Kind, int Number)> Smelters => _positions.Keys.Where(k => k.Kind is "furnace" or "foundry");

    public void Add(string key, int scroll)
    {
        int dot = key.IndexOf('.');
        if (dot <= 0 || !int.TryParse(key[(dot + 1)..], out int id) || id is < 1 or > 400) return;
        string kind = key[..dot];
        if (kind == "cell") _cells.TryAdd(id, scroll);
        else if (Known(kind)) _positions.TryAdd((kind, id), scroll);
    }

    public bool ObserveRows(string? bottom, bool endEvidence)
    {
        Complete = ReachedEnd(ref _bottom, bottom, endEvidence);
        return Complete || _scrolls >= 36 || _stalled >= 8;
    }

    internal static bool ReachedEnd(ref string? previous, string? row, bool endEvidence)
    {
        bool reached = endEvidence && row != null && row == previous;
        previous = row;
        return reached;
    }
}
