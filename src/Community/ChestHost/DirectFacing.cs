using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.DailyChests;

namespace Apap.Community.ChestHost;

public sealed partial class DirectChests
{
    private (WorldPoint At, double? Arrow, double? Error, int Pulse, int Direction, long Start)? _facingFrom;
    private (int Fan, int Depth, bool Other, string Reason)? _lastSkip;
    private int _turnsHere, _lastFacingFan;
    private bool _arrivalTurn, _unverifiedPress;
    private int _facingMs, _noTurnProgress, _spaces;
    private double _sweptDegrees;
    private double? _tapSpeed;
    private long _nextPromptRead, _promptAt;
    private double? _promptArrow;
    private int _returnMs;
    private bool _returned;
    private bool UseAxes => tour.Limit("turnBudgetMs", 0) > 0;
    private bool VerifyFacing => UseAxes || tour.Limit("faceRetryMs", 0) > 0;
    private double? ArrowError { get; set; }
    private bool FacingConfirmed => ArrowError <= (UseAxes ? 25 : 20);

    private void ResetFacing()
    {
        _facingFrom = null;
        _lastSkip = null;
        _turnsHere = 0;
        _facingMs = _noTurnProgress = _spaces = 0;
        _sweptDegrees = 0;
        _tapSpeed = ArrowError = _promptArrow = null;
        _returnMs = 0;
        _returned = false;
        _lastFacingFan = -1;
        _arrivalTurn = _unverifiedPress = false;
    }

    // While a short tap settles, read only the chest text and pickup rows.
    // A single passing hint can guide a short return but cannot authorize F.
    private void WatchPrompt(Frame frame, Scene scene, bool? visible = null)
    {
        if (!UseAxes || _facingFrom is not { Pulse: > 0 } from || _fan != 0 ||
            frame.CapturedMs - from.Start is < 0 or > 500 || _fighting || scene.InCombat) return;
        if (visible != true)
        {
            if (frame.CapturedMs < _nextPromptRead) return;
            _nextPromptRead = frame.CapturedMs + 40;
            if (_signals.Menu(frame, false, .78).Target.Rows == 0) return;
        }
        _sawChest = true;
        _promptAt = frame.CapturedMs;
        _promptArrow = scene.HeadingDeg;
    }

    // Called after a new three-fix window, before any menu action or subsequent descent.
    private void ObserveFacing(RunContext run, Scene scene)
    {
        double bearing = Geometry.Bearing(_position, Target);
        ArrowError = _distance > .25
            ? ChestRequest.FacingError(bearing, _fixes.ElementAt(1).Heading, scene.HeadingDeg) : null;
        _returnMs = 0;
        if (_facingFrom is not { } from) return;
        _facingFrom = null;
        double moved = atlas.DistanceMeters(from.At, _position);
        double? error = ArrowError;
        if (UseAxes)
        {
            _sweptDegrees += Math.Abs(Geometry.Turn(Geometry.Bearing(from.At, Target), bearing));
            _tapSpeed = from.Pulse > 0 ? 1000 * moved / from.Pulse : null;
            if (from.Pulse > 0)
                _noTurnProgress = ChestRequest.TurnProgress(from.Error, error) ? 0 : _noTurnProgress + 1;
            if (!_returned && FacingConfirmed && moved <= .20 && from.Arrow is double before &&
                _promptArrow is double seen && scene.HeadingDeg is double after && run.NowMs - from.Start <= 850)
                _returnMs = ChestRequest.PromptReturn(before, seen, after, bearing, from.Pulse);
        }
        double? delta = from.Arrow is double a && scene.HeadingDeg is double b && error.HasValue
            ? Geometry.Turn(a, b) : null;
        int ms = Math.Abs(from.Pulse);
        long? promptMs = _promptAt == 0 ? null : _promptAt - from.Start;
        run.Log.Add("dailyChests.interact", $"direct id={_spec.ChestId} orient=check arrow={scene.HeadingDeg:F1} bearing={bearing:F1} error={error:F1} aligned={FacingConfirmed} moved={moved:F2} dist={_distance:F2} fan={_fan} descent={_descents} arc={_sweptDegrees:F1} stalled={_noTurnProgress} usedMs={_facingMs} keys={string.Join('+', ApproachWindow.Keys(from.Direction))} ms={ms} before={from.Arrow:F1} deltaDeg={delta:F1} degPerSec={delta * 1000 / ms:F0} promptMs={promptMs} promptArrow={_promptArrow:F1} checkMs={run.NowMs - from.Start}");
    }

    private HandoffStepResult? OrientMount(Scene scene, RunContext run, double camera, bool arrival = false)
    {
        if (!scene.Mounted || !_stablePosition || !_approachConfirmed || _ground || _fighting ||
            scene.InCombat || _interacting || _dismount != 0 || _fixes.Count != 3 ||
            _distance is < .85 or > 2.4 || !double.IsFinite(camera)) return null;
        double bearing = Geometry.Bearing(_position, Target);
        double? error = ArrowError;
        if (arrival && (_arrivalTurn || _descents != 0 || error == null)) return null;
        // Packages without faceRetryMs only request a brief W at the centre of the scan.
        if (!VerifyFacing && (!scene.Flying || _otherRows || _fan is not (0 or 3) ||
            _orientations >= (_fan == 0 ? 1 : 2) || Math.Abs(Geometry.Turn(camera, bearing)) > 10 ||
            error == null && !_turned)) return null;
        HandoffStepResult? Skip(string reason)
        {
            if (!VerifyFacing || _lastSkip == (_fan, _descents, _otherRows, reason)) return null;
            _lastSkip = (_fan, _descents, _otherRows, reason);
            run.Log.Add("dailyChests.interact", $"direct id={_spec.ChestId} orient=skip reason={reason} arrow={scene.HeadingDeg:F1} camera={camera:F1} bearing={bearing:F1} error={error:F1} dist={_distance:F2} other={_otherRows} fan={_fan} descent={_descents}");
            return null;
        }
        if (FacingConfirmed && _returnMs == 0) return Skip("aligned");
        if (!ChestRequest.WithinTurnHeight(_z, _spec.ChestPosition.Z,
                VerifyFacing ? tour.Ground(stops[_index], _position) : null)) return Skip("height");
        if (UseAxes && _sweptDegrees >= 35) return Skip("orbit");
        if (UseAxes && _noTurnProgress >= 2) return Skip("no_progress");
        if (UseAxes && (_orientations >= 10 || _facingMs + 25 > tour.Limit("turnBudgetMs", 0))) return Skip("limit");
        if (VerifyFacing && !UseAxes && (_orientations >= 4 || _fan == 0 && _turnsHere >= 2 ||
            _fan != 0 && _lastFacingFan == _fan)) return Skip("limit");
        if (!Supported(tour.DropSupport(stops[_index], _position))) return Skip("support");

        double? heading = UseAxes && error.HasValue ? scene.HeadingDeg : null;
        int eighth = _returnMs != 0 && heading is double arrow
            ? ApproachWindow.Eighth(camera, arrow + Math.Sign(_returnMs) * 45)
            : ChestRequest.TurnAxis(camera, bearing, _boxOffset, heading);
        double axis = camera + 45 * eighth;
        double speed = game.ForwardFlightRate(run.NowMs);
        // Bound diagonal travel even on mounts that do not normalize the two axes.
        if (eighth % 2 != 0) speed *= Math.Sqrt(2);
        bool canBack = !arrival && _spaces < (UseAxes ? 2 : 1) && _fan == 0;
        int pulse;
        if (UseAxes)
        {
            var tap = ChestRequest.AxisPulse(_distance, speed, error, _tapSpeed, tour.Limit("faceRetryMs", 120),
                tour.Limit("turnBudgetMs", 0) - _facingMs, canBack, _turnsHere > 0, Math.Abs(_returnMs));
            if (tap.Ms < 0)
            {
                // Space is radial even when the next turning key is tangential.
                eighth = ApproachWindow.Eighth(camera, bearing);
                axis = camera + 45 * eighth;
                double radialSpeed = game.ForwardFlightRate(run.NowMs) * (eighth % 2 == 0 ? 1 : Math.Sqrt(2));
                tap.Ms = -Math.Min(-tap.Ms, (int)(1000 * tap.Travel / radialSpeed));
                if (tap.Ms > -25) return Skip("clearance");
            }
            if (tap.Ms == 0) return Skip(error == null ? "arrow" : "clearance");
            pulse = ChestRequest.SupportedTurn(tap, _position, Target, atlas.UnitsPerMeter, axis,
                error >= 65 ? scene.HeadingDeg : null, SafeSurface);
            if (pulse == 0) return Skip("surface");
        }
        else
        {
            bool Safe(double direction, double meters)
            {
                var to = Geometry.Offset(_position, direction, meters * atlas.UnitsPerMeter);
                return atlas.DistanceMeters(to, Target) is >= .85 and <= 2.4 &&
                    Geometry.Distance(Target, _position, to) >= .85 * atlas.UnitsPerMeter && SafeSurface(to);
            }
            int LegacyTap(bool back) => ChestRequest.TurnPulse(_distance, speed, error,
                tour.Limit("faceRetryMs", 0), _turnsHere > 0, back);
            pulse = LegacyTap(canBack);
            if (pulse < 0 && !Safe(axis + 180, -pulse * speed / 1000)) pulse = LegacyTap(false);
            if (pulse == 0) return Skip("clearance");
            if (pulse > 0 && !Safe(axis, pulse * speed / 1000)) return Skip("surface");
        }
        bool back = pulse < 0;
        if (back) _spaces++;
        else
        {
            _arrivalTurn |= arrival;
            _turned = false;
            _orientations++;
            _turnsHere++;
            _lastFacingFan = _fan;
            if (_blindAttempts > 0) _retryProbe = true;
        }
        int direction = eighth + (back ? 4 : 0);
        var keys = ApproachWindow.Keys(direction);
        int ms = Math.Abs(pulse);
        _lastSkip = null;
        if (_returnMs != 0)
        {
            _returned = true;
            run.Log.Add("dailyChests.interact", $"direct id={_spec.ChestId} orient=return promptArrow={_promptArrow:F1} arrow={heading:F1} requested={_returnMs} ms={ms}");
        }
        _promptArrow = null;
        _nextPromptRead = _promptAt = 0;
        if (VerifyFacing) _facingFrom = (_position, heading, error, pulse, direction, run.NowMs);
        _facingMs += ms;
        _checkFacing = true;
        _probe = false;
        _fixes.Clear();
        _stablePosition = false;
        run.Log.Add("dailyChests.interact", $"direct id={_spec.ChestId} orient={(back ? "space" : "face")} arrow={scene.HeadingDeg:F1} camera={camera:F1} bearing={bearing:F1} error={error:F1} dist={_distance:F2} ms={ms} keys={string.Join('+', keys)} other={_otherRows} fan={_fan} descent={_descents} arrival={arrival} box={_boxOffset != null} usedMs={_facingMs}");
        foreach (var key in keys)
            run.Send(new(VerifyFacing ? InputKind.Tap : InputKind.Hold, game.Settings.Bindings[key], ms));
        _ready = run.NowMs + ms + (UseAxes ? 120 : 180);
        return Pending;
    }
}
