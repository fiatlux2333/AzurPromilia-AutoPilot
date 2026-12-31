using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

// Only observations and semantic controls are retained. No screen, typed text or attack rotation.
public enum FarmCue { Lock, Formation, Map, Jump, Descend, Dismount, Forward }
public sealed record FarmRecordStats(int Samples, int Stations, int Flights, int Confirmed, int Relocks, int Missed);
public sealed record FarmTracePoint(long At, WorldPoint Point, bool Flying, double? CameraDeg = null);

public sealed class FarmRecording(AtlasInfo atlas, KiboSite[] departures)
{
    private readonly record struct Edge(long At, FarmCue Key, bool Down);
    private readonly List<Edge> _keys = [];
    private readonly List<FarmTracePoint> _positions = [];
    private readonly Lock _gate = new();
    private long? _inBattle;
    private int _stations, _confirmed, _flights, _relocks, _missed;
    private long _lastPage = -1;
    private long? _groundAt;
    private bool _air;
    public string MapId => atlas.Id;
    public FarmRecordStats Stats
    {
        get { lock (_gate) return new(_positions.Count, _stations, _flights, _confirmed, _relocks, _missed); }
    }

    public void Position(long at, WorldPoint point, bool flying, double? cameraDeg = null)
    {
        lock (_gate)
        {
            if (!atlas.Contains(point) || _positions.Count > 0 && at <= _positions[^1].At) return;
            bool sustained = flying && _positions.Count > 0 && _positions[^1].Flying;
            _positions.Add(new(at, point, flying, cameraDeg));
            if (!flying) _groundAt ??= at;
            if (_groundAt is { } ground && at - ground > 850) _air = false;
            if (flying) _groundAt = null;
            if (_inBattle == null && sustained && !_air) { _flights++; _air = true; }
        }
    }

    // Formation is the observed team page, never an unverified L key.
    public void Cue(long at, FarmCue key, bool down = true)
    {
        lock (_gate)
        {
            if (key == FarmCue.Lock)
            {
                if (!down) return;
                if (_inBattle != null) { _relocks++; return; }
                if (_positions.Count == 0 || _positions[^1].At < _lastPage || at - _positions[^1].At > 1600)
                { _missed++; return; }
                _inBattle = at;
                _stations++;
            }
            else if (key == FarmCue.Formation)
            {
                if (_inBattle == null) return;
                _confirmed++;
                _inBattle = null;
                _lastPage = at;
            }
            else if (key == FarmCue.Map)
            {
                _inBattle = null;
                _lastPage = at;
                _air = false;
                if (_keys.Count > 0 && _keys[^1].Key == FarmCue.Map) _keys.RemoveAt(_keys.Count - 1);
            }
            else if (_inBattle != null) return;
            if (key == FarmCue.Dismount && down) _groundAt = at;
            _keys.Add(new(at, key, down));
        }
    }

    // Convert a stopped recording. A map visit only separates lines after loading
    // or a discontinuous change of position at a registered landing.
    public Route[] Convert(string name, double speed)
    {
        var poses = _positions.ToArray();
        var keys = _keys.OrderBy(k => k.At).ToArray();
        if (poses.Length == 0 || _stations == 0) throw new DataError("farmRecord.empty");
        var boundaries = new List<long> { poses[0].At };
        foreach (var map in keys.Where(k => k.Key == FarmCue.Map))
        {
            var before = Array.FindLast(poses, p => p.At < map.At);
            var after = Array.Find(poses, p => p.At > map.At);
            if (before == null || after == null || after.At <= boundaries[^1]) continue;
            var landing = Departure(after.Point);
            if (atlas.DistanceMeters(before.Point, after.Point) >= 28 ||
                landing.Teleport != null && after.At - map.At >= 3200) boundaries.Add(after.At);
        }
        boundaries.Add(long.MaxValue);
        List<Route> routes = [];
        for (int i = 1; i < boundaries.Count; i++)
        {
            long from = boundaries[i - 1], until = boundaries[i];
            var segment = poses.Where(p => p.At >= from && p.At < until).ToArray();
            var inputs = keys.Where(e => e.At >= from && e.At < until).ToArray();
            if (!inputs.Any(e => e.Key == FarmCue.Lock)) continue;
            var start = Departure(segment[0].Point);
            List<Waypoint> points = [start];
            long cursor = from;
            foreach (var contact in inputs.Where(k => k.Key == FarmCue.Lock))
            {
                var path = segment.Where(p => p.At >= cursor && p.At <= contact.At).ToList();
                if (path.Count == 0 || contact.At - path[^1].At > 1600) throw new DataError("farmRecord.position");
                // The fading formation overlay occasionally shifts the first one or
                // two minimap matches. Keep the continuous ground track after it.
                if (cursor != from && path.Count >= 3)
                {
                    int skip = 0;
                    for (int j = 1; j < path.Count && path[j].At - path[0].At <= 650; j++)
                    {
                        long dt = path[j].At - path[j - 1].At;
                        if (path[j].Flying || path[j - 1].Flying) break;
                        if (atlas.DistanceMeters(path[j - 1].Point, path[j].Point) > 2 + .012 * dt) skip = j;
                    }
                    path.RemoveRange(0, skip);
                }
                var controls = inputs.Where(e => e.At >= cursor && e.At <= contact.At).ToArray();
                // A lock snaps the camera to its target. Only pre-click samples from
                // the current approach belong to the recorded approach direction.
                var yaw = path.FindLast(p => contact.At - p.At <= 500 && p.CameraDeg is >= 0 and < 360)?.CameraDeg;
                AddLeg(points, path, controls, speed, yaw);
                cursor = inputs.FirstOrDefault(e => e.At > contact.At && e.Key is FarmCue.Formation or FarmCue.Map).At;
                if (cursor == 0) break;
            }
            string title = $"{name.Trim()} {routes.Count + 1:00} {start.BossName ?? start.Interaction}".Trim();
            var route = new Route("", title, atlas.Id, atlas.Version, 1, points.ToArray(), Purpose: RoutePurpose.Mixed,
                FarmVersion: 1, FarmOrigin: "recording").Checked(atlas);
            if (MixedRoute.PreviewReason(route) is { } reason) throw new DataError(reason);
            routes.Add(route);
        }
        if (routes.Count == 0) throw new DataError("farmRecord.empty");
        return [.. routes];
    }

    private Waypoint Departure(WorldPoint measured)
    {
        var start = SpawnRoute.Departures(atlas, departures, measured, null).FirstOrDefault();
        if (start == null || atlas.DistanceMeters(start.Position, measured) > 13)
            return new(measured.X, measured.Y, PointId: "p1");
        return start;
    }

    private void AddLeg(List<Waypoint> points, List<FarmTracePoint> path, Edge[] cues, double speed, double? yaw)
    {
        // Pin transitions and holds before simplifying the measured XY polyline.
        var cuts = new SortedSet<int> { 0, path.Count - 1 };
        var actions = new Dictionary<int, List<FarmAction>>();
        int Nearest(long t) => Enumerable.Range(0, path.Count).MinBy(i => Math.Abs(path[i].At - t));
        void ActionAt(int index, FarmAction action)
        {
            cuts.Add(index);
            if (!actions.TryGetValue(index, out var list)) actions[index] = list = [];
            // A moving lift must be the last action before an airborne leg.
            if (list.Count > 0 && list[^1].Mode == AltitudeMode.Smooth)
                list[^1] = list[^1] with { Mode = AltitudeMode.Stop };
            list.Add(action);
        }
        var air = new bool[path.Count];
        bool airborne = false;
        long launched = -1, flightHud = -1;
        int launchIndex = -1;
        for (int i = 0; i < path.Count; i++)
        {
            var p = path[i];
            if (p.Flying && !airborne && i + 1 < path.Count && path[i + 1].Flying)
            {
                // During the takeoff animation the minimap can briefly be unreadable.
                // Backdate only a close triple tap followed by sustained flight HUD.
                var taps = cues.Where(c => c.Key == FarmCue.Jump && c.Down && c.At >= p.At - 3200 && c.At <= p.At + 180).ToArray();
                launched = taps.Length >= 3 && taps[^1].At - taps[^3].At <= 1350 ? taps[^3].At : p.At;
                flightHud = p.At;
                launchIndex = Math.Min(i, Nearest(launched));
                ActionAt(launchIndex, new("takeoff"));
                for (int j = launchIndex + 1; j < i; j++) air[j] = true;
                airborne = true;
            }
            air[i] = airborne && i != launchIndex;
            if (!airborne) continue;
            if (i < path.Count - 1)
            {
                if (p.Flying) continue;
                // A short HUD occlusion while turning is not a landing.
                bool dismounted = cues.Any(c => c.Key == FarmCue.Dismount && c.Down && c.At >= launched && c.At <= p.At + 120);
                if (!dismounted && path.Skip(i + 1).TakeWhile(q => q.At <= p.At + 850).Any(q => q.Flying)) continue;
            }
            {
                var land = cues.FirstOrDefault(c => c.Key == FarmCue.Dismount && c.Down && c.At >= launched && c.At <= p.At + 120);
                int end = land.At > 0 ? Math.Clamp(Nearest(land.At), launchIndex, i) : i;
                for (int j = end + 1; j <= i; j++) air[j] = false;
                var lifts = cues.Where(c => c.Down && c.Key is FarmCue.Jump or FarmCue.Descend &&
                    c.At >= launched && c.At < path[end].At).ToArray();
                foreach (var lift in lifts)
                {
                    var next = cues.FirstOrDefault(c => c.Key == lift.Key && c.At > lift.At);
                    if (next.Down || next.At <= lift.At) continue;
                    long up = next.At;
                    long start = Math.Max(lift.At, flightHud);
                    long hold = Math.Min(up, path[end].At) - start;
                    if (hold < 280) continue;
                    int index = Math.Clamp(Nearest(start), launchIndex, end);
                    if (atlas.DistanceMeters(path[index].Point, path[launchIndex].Point) < 2) index = launchIndex;
                    bool forward = cues.LastOrDefault(c => c.Key == FarmCue.Forward && c.At <= start).Down ||
                        cues.Any(c => c.Key == FarmCue.Forward && c.Down && c.At > start && c.At < up);
                    double moved = atlas.DistanceMeters(path[Nearest(Math.Min(up, path[end].At))].Point, path[index].Point);
                    bool moving = moved > (forward ? 2 : 4);
                    ActionAt(index, new(lift.Key == FarmCue.Jump ? "ascend" : "descend",
                        Math.Round(hold * .001 * FlightSpeed.Scale(speed), 3), moving && index < end ? AltitudeMode.Smooth : AltitudeMode.Stop));
                }
                ActionAt(end, new("dismount"));
                airborne = false;
            }
        }

        int[] anchors = [.. cuts];
        for (int i = 1; i < anchors.Length; i++) Simplify(path, anchors[i - 1], anchors[i], cuts);
        foreach (int j in cuts)
        {
            var sample = path[j];
            var p = sample.Point;
            bool station = j == path.Count - 1;
            var commands = actions.GetValueOrDefault(j);
            double gap = atlas.DistanceMeters(points[^1].Position, p);
            var fight = station ? new FarmStation(0, 0, Mode: "normal", Search: "rotate", Combat: "s")
                { LockYawDeg = yaw } : null;
            if (!station && commands == null && (gap < 3 || j == 0 && gap < 6)) continue;
            if (!station && commands != null && gap < 2 && !air[j] && points[^1].Actions == null)
            {
                points[^1] = points[^1] with { Actions = commands.ToArray() };
                continue;
            }
            if (!station && commands == null && atlas.DistanceMeters(p, path[^1].Point) < 3) continue;
            points.Add(new(Math.Round(p.X, 3), Math.Round(p.Y, 3),
                station || commands != null ? WaypointKind.Stop : WaypointKind.Pass,
                Radius: station ? 2.8 : 3.5, Travel: air[j] ? Travel.Air : Travel.Ground,
                Station: fight,
                PointId: "p" + (points.Count + 1), Actions: commands?.ToArray())
            { DirectGround = !air[j] });
        }
    }

    private void Simplify(List<FarmTracePoint> path, int lo, int hi, SortedSet<int> keep)
    {
        var pending = new Stack<(int, int)>();
        pending.Push((lo, hi));
        while (pending.TryPop(out var interval))
        {
            var (left, right) = interval;
            int split = -1;
            double max = atlas.UnitsPerMeter * (path[right].Flying ? 2.4 : 1.8);
            for (int i = left + 1; i < right; i++)
            {
                var offset = Geometry.Distance(path[i].Point, path[left].Point, path[right].Point);
                if (offset <= max) continue;
                max = offset;
                split = i;
            }
            if (split < 0) continue;
            keep.Add(split);
            pending.Push((left, split));
            pending.Push((split, right));
        }
    }
}
