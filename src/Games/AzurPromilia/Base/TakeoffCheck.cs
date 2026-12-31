using Apap.Core;
using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Base;

internal enum LaunchStep { Wait, Press, Failed, Mounted }

internal sealed class TakeoffCheck
{
    private readonly ConfirmTracker _onFoot = new(2, 2);
    private long? _settling, _outsideSince;
    private int _attempts;
    private long _capture;
    public long Started { get; private set; }

    public void Reset()
    {
        Started = _attempts = 0;
        Reobserve();
    }

    public void Reobserve()
    {
        _outsideSince = _settling = null;
        _onFoot.Reset();
    }

    // Keep a single window per approach, even if fixes alternate across the edge.
    public bool RecheckingPosition(long capturedMs) =>
        capturedMs - (_outsideSince ??= capturedMs) < 450;

    public void LostView() => _onFoot.Reset();

    // Called only within the takeoff radius, with a measured fix and no flight indication.
    public LaunchStep Check(GameSession game, RunContext run, Frame frame, Scene scene, bool mixed, bool retry)
    {
        long now = run.NowMs;
        if (Started == 0)
        {
            _settling ??= now;
            if (now - _settling < (scene.Mounted ? 1800 : 450))
            {
                run.Status("nav.checkFlight");
                return LaunchStep.Wait;
            }
            return scene.Mounted ? LaunchStep.Mounted : LaunchStep.Press;
        }
        if (now - Started < LaunchWindow.VerifyMs) return LaunchStep.Wait;
        if (retry && LaunchWindow.Open(_attempts, now, Started))
        {
            if (_capture != frame.CaptureId) _onFoot.Reset();
            _capture = frame.CaptureId;
            bool grounded = game.Foreground &&
                scene is { Page: "ap.world", Overlay: null, MiniMap: not null, Mounted: false, InCombat: false };
            if (!LaunchWindow.CanSample(_attempts, now, frame.CapturedMs, Started, grounded) ||
                !mixed && !OnFoot(frame))
                _onFoot.Reset();
            else if (_onFoot.ConfirmCurrent(true, frame.CapturedMs, 120))
            {
                run.Release();
                return LaunchStep.Press;
            }
            return LaunchStep.Wait;
        }
        return scene.Mounted && retry ? LaunchStep.Mounted : LaunchStep.Failed;
    }

    private static bool OnFoot(Frame frame)
    {
        using var pixels = frame.View();
        using var content = pixels.Crop(frame.Content);
        return SkillIcons.OnFootControls(content);
    }

    public async ValueTask<bool> LaunchAsync(GameSession game, RunContext run, Frame frame, Scene scene,
        Route route, int index, CancellationToken token)
    {
        if (_attempts == 1) Log(run, frame, scene, route, index, "retry");
        run.Status("nav.takeoff");
        Started = run.NowMs;
        _attempts++;
        Log(run, frame, scene, route, index, "before");
        bool complete = await TakeoffTiming.LaunchAsync(game, frame, scene, run, token).ConfigureAwait(false);
        // Only the next observed scene decides success, even if focus changed during the key sequence.
        if (!complete)
            run.Stage("nav.launchInterrupted", $"line={route.Id} point={index + 1} attempt={_attempts} " +
                $"foreground={game.Foreground} current={game.IsCurrent(frame)}");
        return complete;
    }

    public void Log(RunContext run, Frame frame, Scene scene, Route route, int index, string phase) =>
        run.Stage(route.Purpose == RoutePurpose.Mixed ? "farmShiny.launchCheck" : "nav.launchCheck",
            $"point={index + 1} attempt={_attempts} phase={phase} mounted={scene.Mounted} flying={scene.Flying} " +
            $"combat={scene.InCombat} mini={scene.MiniMap != null} elapsed={(Started == 0 ? 0 : run.NowMs - Started)}ms " +
            $"age={run.NowMs - frame.CapturedMs}ms line={route.Id}");
}
