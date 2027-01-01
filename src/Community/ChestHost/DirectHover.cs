using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.DailyChests;

namespace Apap.Community.ChestHost;

public sealed partial class DirectChests
{
    private int _descents, _pressesAtDescent;
    private LandingSupport? _blockedDescent;
    private long? _cameraLostAt, _mountWaitAt, _fixWaitAt;
    private bool _cameraTurned, _seekingSupport;
    private int _orientations, _padStalls;
    private bool _turned, _checkFacing, _lifted, _evading;

    private void ResetHover()
    {
        _descents = _pressesAtDescent = 0;
        _blockedDescent = null;
        _cameraLostAt = _mountWaitAt = _fixWaitAt = null;
        _cameraTurned = _seekingSupport = false;
        _orientations = _padStalls = 0;
        _turned = _checkFacing = _lifted = _evading = false;
        ResetFacing();
    }

    private HandoffStepResult? LiftToClear(Scene scene, RunContext run)
    {
        var stop = stops[_index];
        if (_lifted || !scene.Flying || scene.InCombat || !_approachConfirmed || !_stablePosition ||
            _ground || _fighting || _interacting || _dismount != 0 || stop.Cave || stop.Walk != null ||
            _spec.AllowWalkDismount == false || _distance > 6 || _aimed ||
            !_depthTried && Math.Max(_stalls, _padStalls) < 2 ||
            _distance is >= .85 and <= 2.4) return null;
        double floor = _spec.ChestPosition.Z;
        if (_z < floor - 2 || _z > floor + 2.2) return null;
        var to = tour.RecoveryPad(stop, _leg, _position, request.DistanceCm / 100d, Math.Max(_stalls, _padStalls) >= 2);
        if (to == null) return null;
        bool lift = tour.ClearLaunch(_position, floor);
        if (lift && !Adjust(run, floor + 2.7)) return null;
        _lifted = _evading = true;
        _alignmentDone = _seekingSupport = _depthTried = _probe = false;
        _retryProbe |= _blindAttempts > 0;
        _landingTarget = to;
        _landingGap = double.PositiveInfinity;
        _drift = default;
        _padStalls = _stalls = _turns = _fan = 0;
        _previous = double.NaN;
        run.Log.Add("dailyChests.height", $"direct id={_spec.ChestId} liftClear={lift} dist={_distance:F2} to={to}");
        return Pending;
    }

    private HandoffStepResult WaitForCamera(Scene scene, RunContext run)
    {
        long elapsed = run.NowMs - (_cameraLostAt ?? run.NowMs);
        if (elapsed >= 1800) return Review(run, "direct_camera_lost");
        if (elapsed >= 450 && !_cameraTurned && !scene.InCombat)
        {
            // Change the minimap background once, then re-read. Never walk on a guessed bearing.
            _cameraTurned = true;
            run.Log.Add("dailyChests.interact", $"direct id={_spec.ChestId} camera=retry dist={_distance:F2}");
            game.TurnToward(run, scene, 25, options.TurnSettleMs);
            _course.Reset(false);
            _ready = run.NowMs + options.TurnSettleMs;
        }
        return Pending;
    }

    // The package chooses when to close the gap. The host bounds movement and
    // requires a new interaction between attempts, even across restarts.
    private HandoffStepResult? DescendMounted(Scene scene, RunContext run, bool persistent = false)
    {
        if (!scene.Flying || !_approachConfirmed || !_stablePosition || _ground || _fighting ||
            scene.InCombat || _dismount != 0 || _interacting && !persistent ||
            _descents >= 2 || _descents != 0 && _presses <= _pressesAtDescent ||
            VerifyFacing && !persistent && _descents > 0 && (_unverifiedPress || !FacingConfirmed) ||
            _presses >= tour.Limit("maxPress", 5) || _distance is < .85 or > 2.4) return null;
        var (planned, extra, support) = tour.PlanDescent(stops[_index], _leg, _position, _z);
        if (extra <= 0)
        {
            if (_blockedDescent != support)
                run.Log.Add("dailyChests.height", $"direct id={_spec.ChestId} mountedDescent=skip support={support} dist={_distance:F2} z={_z:F2} depth={_descents}");
            _blockedDescent = support;
            return null;
        }
        int ms = (int)Math.Round(Math.Abs(game.StationaryFlightSeconds(-planned - extra, run.NowMs)) * 1000);
        if (ms is <= 0 or > 2000) return null;
        _descents++;
        _blockedDescent = null;
        _tapSpeed = null;
        _turnsHere = 0;
        _lastFacingFan = -1;
        _pressesAtDescent = _presses;
        _depthTried = true;
        _retryProbe = !persistent && _blindAttempts > 0;
        _probe = _aimed = _alignmentDone = _seekingSupport = _evading = false;
        _landingTarget = null;
        _landingGap = double.PositiveInfinity;
        _drift = default;
        _turns = _fan = _stalls = 0;
        _previous = double.NaN;
        _z -= planned;
        run.Log.Add("dailyChests.height", $"direct id={_spec.ChestId} mountedDescent={_descents} dist={_distance:F2} support={support} plan={planned:F2} extra={extra:F2} ms={ms} z={_z:F2}");
        return Key(run, "descend", ms, 190);
    }
}
