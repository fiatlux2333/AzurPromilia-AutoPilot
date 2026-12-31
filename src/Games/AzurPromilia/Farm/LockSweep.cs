using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

internal enum SweepDecision { Wait, Probe, Turn, Engage, Empty, Frozen }

// Stationary ordinary mobs only. Both farm modes use the same lock evidence
// and camera steps. Each call consumes at most one fresh game frame.
internal sealed class LockSweep
{
    // Keep only the attempted direction across an unconfirmed attack. Its
    // images and lock evidence must never be used for the next direction.
    internal readonly record struct Cursor(long Capture, int Probe, double? Origin, int Direction, double? ExitYaw);
    public Cursor Current => new(_capture, Math.Max(1, Probes), _origin, _direction, _exitYaw);
    private bool _advance;
    private const int Side = 24 * 18;
    private readonly byte[] _before = new byte[2 * Side];
    private readonly byte[] _previous = new byte[2 * Side];
    private long _sampleAt;
    private double? _probeYaw, _lastYaw;
    private bool _live, _retryTurn;
    public bool ByTurn { get; private set; }
    public bool ByDifference { get; private set; }
    private long _sent, _settle, _capture, _sequence = -1;
    private bool _changed, _sawStar;
    private long? _starAt;
    private double? _turnFrom, _origin, _exitYaw;
    private int _direction = 1;
    public int Probes { get; private set; }
    public int Pixels { get; private set; }

    public void Reset()
    {
        Probes = Pixels = 0;
        _sent = _settle = _capture = 0;
        _sequence = -1;
        _origin = _turnFrom = _probeYaw = _exitYaw = null;
        _direction = 1;
        ByDifference = ByTurn = _retryTurn = _advance = false;
        _changed = _sawStar = false;
        _starAt = null;
    }

    public bool ResumeAfterMiss(Cursor cursor)
    {
        Reset();
        if (cursor.Probe >= 4) return false;
        (_capture, Probes, _origin, _direction, _exitYaw) =
            (cursor.Capture, cursor.Probe, cursor.Origin, cursor.Direction, cursor.ExitYaw);
        _advance = true;
        return true;
    }

    public static SweepDecision Decide(int probes, long elapsed, bool star, bool supported,
        bool changed, int feedbackMs, bool accumulated = false, bool cameraReady = false, long? sinceStar = null,
        bool rescan = false)
    {
        bool recent = sinceStar is >= 0 and <= 240;
        // After combat, lingering effects can move both sides of the image.
        // Motion affects settling time only. A star or two blocked turns can lock.
        if (rescan ? star : accumulated || star && (supported || changed || recent)) return SweepDecision.Engage;
        if (recent) return SweepDecision.Wait;
        int wait = cameraReady ? (changed ? 210 : 135) : changed ? 560 : 285;
        if (star || elapsed < Math.Max(wait, feedbackMs + 100)) return SweepDecision.Wait;
        return probes >= 4 && !cameraReady ? SweepDecision.Empty : SweepDecision.Turn;
    }

    // A mixed station can have a return to its launch point before the next leg.
    // Use the same expanded commands as the route runner, without moving its cursor.
    internal static double? DepartureYaw(Route line, int index, WorldPoint here)
    {
        var points = line.Points;
        if (index >= points.Length) return null;
        var station = points[index];
        if (line.Purpose == RoutePurpose.Mixed && here.DistanceTo(station.Position) > station.Radius &&
            MixedRoute.Commands(line, index).Skip(1).Any(c => c.Action.Kind == "ground"))
            return Geometry.Bearing(here, station.Position);

        int end = points.Length + (line.Loop && line.Purpose is not (RoutePurpose.Mixed or RoutePurpose.FarmShiny) ? 1 : 0);
        for (int i = index + 1; i < end; i++)
        {
            var next = points[i % points.Length];
            if (next.Teleport != null) break;
            if (here.DistanceTo(next.Position) > next.Radius) return Geometry.Bearing(here, next.Position);
            if (next.Station != null || next.Kind == WaypointKind.Interact) break;
        }
        return null;
    }

    // Either order visits the same four headings. Choose the closer fourth view
    // unless it would leave too little motion to test whether the camera is pinned.
    internal static int ScanDirection(double origin, double exit)
    {
        double delta = Geometry.Turn(origin, exit);
        int closest = delta > 0 ? -1 : 1;
        return Math.Abs(Math.Abs(delta) - 90) < 30 ? -closest : closest;
    }

    private static double ExitTurn(double delta) => Math.CopySign(Math.Max(30, Math.Abs(delta)), delta);

    internal static double TurnAngle(int probes, int direction, double? origin, double? camera, double? exitYaw)
    {
        if (camera is not double yaw) return direction * 90;
        if (probes == 4 && exitYaw is double exit) return ExitTurn(Geometry.Turn(yaw, exit));
        if (origin is not double start) return direction * 90;
        double delta = Geometry.Turn(yaw, start + direction * probes * 90);
        return direction * Math.Clamp(direction * delta, 68, 112);
    }

    // Once a turn has started, motion can come from the turn itself. Confirm a
    // pinned camera with a second turn, without another middle-button toggle.
    internal static SweepDecision AfterTurn(double turned, bool retried, long settledMs, bool live, double? exitError = null)
    {
        if (Math.Abs(turned) > 12)
        {
            bool partial = exitError is double error ? Math.Abs(error) > 30 : turned < 60;
            return !retried && partial ? SweepDecision.Turn : SweepDecision.Probe;
        }
        if (settledMs < 110) return SweepDecision.Wait;
        if (!retried) return SweepDecision.Turn;
        if (live) return SweepDecision.Engage;
        return settledMs < 2000 ? SweepDecision.Wait : SweepDecision.Frozen;
    }

    public SweepDecision Observe(Frame frame, long now, bool star, bool target, double? camera,
        double pixelsPerDegree, int feedbackMs, double? exitYaw = null, bool rescan = false)
    {
        if (_capture != frame.CaptureId) Reset();
        if (frame.Sequence == _sequence) return SweepDecision.Wait;
        (_capture, _sequence) = (frame.CaptureId, frame.Sequence);
        // Never turn or press the toggle against an existing or late lock.
        if (star && _sent == 0) return SweepDecision.Engage;
        if (_advance)
        {
            _advance = false;
            _turnFrom = camera;
            return Turn(TurnAngle(Probes, _direction, _origin, camera, _exitYaw));
        }
        if (_sent != 0)
        {
            if (frame.CapturedMs <= _sent) return SweepDecision.Wait;
            long elapsed = frame.CapturedMs - _sent;
            bool accumulated = elapsed >= 75 && frame.CapturedMs - _sampleAt >= 40 && Difference(frame, camera);
            if (!_live && !star) return elapsed >= 2000 ? SweepDecision.Frozen : SweepDecision.Wait;
            var result = Decide(Probes, elapsed, star, _sawStar || target, _changed, feedbackMs, accumulated,
                _probeYaw.HasValue && camera.HasValue, frame.CapturedMs - _starAt, rescan);
            ByDifference = !rescan && !star && accumulated;
            _sawStar = star;
            if (star) _starAt = frame.CapturedMs;
            if (result != SweepDecision.Turn) return result;
            _sent = 0;
            _turnFrom = camera;
            _retryTurn = false;
            return Turn(TurnAngle(Probes, _direction, _origin, camera, _exitYaw));
        }
        if (frame.CapturedMs < _settle) return SweepDecision.Wait;
        // Give the cone a chance to reappear. Losing it is not evidence of
        // a pinned camera. Continue with the marker-only path if necessary.
        if (_turnFrom.HasValue && !camera.HasValue && frame.CapturedMs < _settle + 800)
            return SweepDecision.Wait;
        if (_turnFrom is double previous && camera is double current)
        {
            double turned = _direction * Geometry.Turn(previous, current);
            double? error = Probes == 4 && _exitYaw is double goal ? Geometry.Turn(current, goal) : null;
            if (_retryTurn && !_live && frame.CapturedMs - _sampleAt >= 40) Difference(frame, camera);
            var result = AfterTurn(turned, _retryTurn, frame.CapturedMs - _settle, _live, error);
            // A partial turn can be a lock snapping to a target off-centre.
            // Measure the corrective movement from the new heading.
            if (result == SweepDecision.Turn)
            {
                _retryTurn = true;
                Baseline(frame, current);
                _turnFrom = current;
                return Turn(error is double remaining ? ExitTurn(remaining) :
                    _direction * Math.Clamp(90 - turned, 30, 90));
            }
            ByTurn = result == SweepDecision.Engage;
            if (result != SweepDecision.Probe) return result;
        }
        if (Probes >= 4) return SweepDecision.Empty;
        if (Probes == 0)
        {
            _origin = camera;
            _exitYaw = exitYaw;
            if (camera.HasValue && exitYaw.HasValue) _direction = ScanDirection(camera.Value, exitYaw.Value);
        }
        Baseline(frame, camera);
        _starAt = null;
        _sawStar = ByDifference = ByTurn = false;
        _turnFrom = null;
        _sent = now;
        Probes++;
        return SweepDecision.Probe;

        SweepDecision Turn(double degrees)
        {
            Pixels = Math.Sign(degrees) * Math.Max(1, (int)Math.Round(Math.Abs(degrees) * pixelsPerDegree));
            _settle = now + Math.Max(190, feedbackMs);
            return SweepDecision.Turn;
        }
    }

    // Split a single turn into bounded packets on the input thread. No
    // intervening render is needed between packets for the same view.
    public IEnumerable<int> TurnParts()
    {
        int count = (Math.Abs(Pixels) + Geometry.MaxTurnPixels - 1) / Geometry.MaxTurnPixels;
        for (int i = 0; i < count; i++)
            yield return (i + 1) * Pixels / count - i * Pixels / count;
    }

    private void Baseline(Frame frame, double? camera)
    {
        Sample(frame, _before);
        _previous.AsSpan().Clear();
        _probeYaw = _lastYaw = camera;
        _sampleAt = 0;
        _changed = _live = false;
    }

    // Two consecutive absolute-difference maps. Capping each pixel prevents
    // a single bright flash from substituting for repeated background motion.
    private bool Difference(Frame frame, double? camera)
    {
        Span<byte> current = stackalloc byte[2 * Side];
        Sample(frame, current);
        int left = 0, right = 0, active = 0;
        for (int i = 0; i < current.Length; i++)
        {
            int d = Math.Abs(current[i] - _before[i]);
            _live |= d != 0;
            if (d >= 8) active++;
            byte capped = (byte)Math.Min(10, d);
            if (_previous[i] + capped >= 15)
            {
                if (i < Side) left++;
                else right++;
            }
            _previous[i] = capped;
        }
        _sampleAt = frame.CapturedMs;
        _changed |= active >= Side / 4;
        double? pan = _probeYaw is double start && _lastYaw is double previous && camera is double end
            ? Math.Max(Math.Abs(Geometry.Turn(start, previous)), Math.Abs(Geometry.Turn(start, end))) : null;
        _lastYaw = camera;
        return Sustained(left, right, Side, pan);
    }

    // A 10-degree settling pan produced a strong two-sided change on live
    // footage. Require a steadier camera here than for a failed 90-degree turn.
    internal static bool Sustained(int left, int right, int side, double? pan) =>
        pan is <= 5 && Math.Min(left, right) * 5 >= side && (left + right) * 2 >= side;

    // Box-filter a sparse grid in the upper background. Exclude the lower
    // grass, player, minimap and party list. No screenshot survives the call.
    private static void Sample(Frame frame, Span<byte> output)
    {
        var area = frame.Content;
        var pixels = frame.Pixels;
        int index = 0;
        for (int side = 0; side < 2; side++)
        for (int y = 0; y < 18; y++)
        for (int x = 0; x < 24; x++)
        {
            int left = area.X + (26 + side * 48) * area.Width / 128 + x * area.Width * 28 / (24 * 128);
            int top = area.Y + 10 * area.Height / 72 + y * area.Height * 24 / (18 * 72);
            int sum = 0;
            for (int dy = 0; dy < 4; dy++)
            for (int dx = 0; dx < 4; dx++)
            {
                int py = top + dy * area.Height / 216;
                int px = left + dx * area.Width / 440;
                int i = py * frame.Stride + px * 4;
                sum += pixels[i] + 2 * pixels[i + 1] + pixels[i + 2];
            }
            output[index++] = (byte)(sum / 64);
        }
    }
}
