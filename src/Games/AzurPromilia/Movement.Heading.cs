using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class Movement
{
    internal HudProfile? WideHud { get; init; }
    private bool _probedHeading;
    private (WorldPoint Start, long Capture, long Sequence, long Until)? _walkProbe;

    private CameraBearing? ReadCamera(Frame frame, Scene scene, WorldPoint p, RunContext run, out int? score)
    {
        score = Locator?.CameraScore(p);
        return CameraQuality.Allows(score) ? Locator?.Camera(frame, scene, p, run.Live.Confidence) : null;
    }

    private double? GroundCone(Frame frame, Scene scene)
    {
        if (WideHud == null || scene.FrameId != frame.Sequence || scene.Page != "ap.world" ||
            scene.Overlay != null || scene.CameraDeg == null || scene.MiniMap is not { } mini) return null;
        return MouseCourse.GroundCone(scene.CameraDeg, Compass.Camera(frame, mini, WideHud));
    }

    private void Publish(Frame frame, RunContext run, double? facing)
    {
        var view = new SteeringView(facing, facing.HasValue ? _course.Source : "lost", frame.CaptureId, frame.CapturedMs);
        run.Update(run.Live with { Steering = view });
    }

    internal void StationaryFlight(Frame frame, Scene scene, WorldPoint p, RunContext run)
    {
        if (_moving || _script.Busy || !scene.Flying || frame.CapturedMs < _turnUntil) return;
        _beforeTurn = null;
        var visual = ReadCamera(frame, scene, p, run, out _);
        var facing = _course.Observe(visual, null, null, frame.CapturedMs, stationaryFlight: true);
        Publish(frame, run, facing);
    }

    private static bool WalkingFix(Frame frame, Scene scene, WorldPoint p, RunContext run) =>
        scene is { Page: "ap.world", Overlay: null, MiniMap: not null, Mounted: false, InCombat: false } &&
        scene.FrameId == frame.Sequence && run.Live.PoseCapture == frame.CaptureId &&
        run.Live.PoseMs == frame.CapturedMs && run.Live.Pose == p && run.Live.Confidence >= .46;

    private DriveResult LostHeading(Frame frame, Scene scene, WorldPoint p, RunContext run, long now,
        bool guardedWalk, double drift)
    {
        FreezePrediction(frame.CapturedMs, reason: "heading");
        if (_unorientedAt == 0) _unorientedAt = now;
        long wait = now - _unorientedAt;
        if (wait < 350) return DriveResult.Moving;
        bool stopped = !_moving && drift < .5;
        Halt(run, true);
        run.Status("nav.heading");
        if (wait > 2200)
        {
            run.Log.Add("nav.cameraFusion", $"reanchor=headingTimeout waitMs={wait} turns={_turnsWithoutMotion} turnCreditMs={_course.TurnCreditMs}");
            return DriveResult.Reanchor;
        }
        // At most one short, leased forward press per destination, including reanchors.
        if (!guardedWalk || _probedHeading || !stopped || wait < 650 || Returning ||
            _groundExit != null || !WalkingFix(frame, scene, p, run)) return DriveResult.Moving;

        _probedHeading = true;
        // Facing is unknown. Check the surrounding floor and fences, not just the intended leg.
        for (int angle = 0; angle < 360; angle += 45)
            if (!ClearPreview(p, angle, 2.8, false))
            {
                run.Log.Add("nav.headingProbe", "skip=clearance");
                return DriveResult.Moving;
            }
        int ms = (int)Math.Clamp(2100 / Speed, 100, 360);
        _walkProbe = (p, frame.CaptureId, frame.Sequence, now + ms);
        run.Stage(run.Live with { Status = "nav.headingProbe", Prediction = null }, $"forwardMs={ms}");
        run.Send(new(InputKind.Hold, settings.Bindings["forward"], ms));
        return DriveResult.Moving;
    }

    private DriveResult ObserveWalk(Frame frame, Scene scene, WorldPoint p, RunContext run)
    {
        var probe = _walkProbe!.Value;
        bool current = frame.CaptureId == probe.Capture && WalkingFix(frame, scene, p, run);
        bool fresh = current && frame.Sequence > probe.Sequence && frame.CapturedMs >= probe.Until;
        bool measured = fresh && frame.CapturedMs - probe.Until <= 650 &&
            _course.WalkFix(probe.Start, p, scene.HeadingDeg, frame.CapturedMs);
        if (!measured && current && run.NowMs < probe.Until + 650) return DriveResult.Moving;

        Halt(run, false);
        run.Log.Add("nav.headingProbe", $"measured={measured} moved={probe.Start.DistanceTo(p):F2}m bearing={(measured ? _course.Angle : null):F1}");
        if (!measured) return DriveResult.Moving; // Keep the original heading timeout.
        _unorientedAt = 0;
        _turnsWithoutMotion = 0;
        _path = null;
        Publish(frame, run, _course.Angle);
        return DriveResult.Moving;
    }
}
