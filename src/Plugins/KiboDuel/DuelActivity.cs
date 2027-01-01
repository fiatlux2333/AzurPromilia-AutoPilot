using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.KiboDuel;

public sealed class DuelActivity(GameSession game, Job job, RunJournal journal) : IActivity
{
    public static readonly PluginSpec Spec = new("duel", "task.duel", "1.0.0", ["category", "quantity", "duel"],
        OutputField.Actions, OutputField.Result) { AllowsBindings = false };

    public static bool Accepts(Job job) => job.Category is "matches" or "win" or "map" or "daily" or "weekly" &&
        job.Quantity is >= 1 and <= 99 && string.IsNullOrEmpty(job.RouteId) && job.Rounds == 1 &&
        !job.Resume && !job.Loop && job.IntervalSec == 0 && (job.Duel == null ||
            job.Duel.LossLimit is >= 1 and <= 9 && (job.Category == "map" || job.Duel is { Claim: false, LossLimit: 2 }));

    public string Label => Spec.NameKey;
    public int Count => job.Quantity;
    private readonly DuelOptions _options = job.Duel ?? new();
    private readonly DuelProgress _progress = new(job, journal);
    private readonly DuelMap? _map = job.Category == "map" ? new(job.Duel ?? new()) : null;
    private bool _playing, _settled, _metOpponent, _replacing;
    private bool _editing, _claiming, _receipt;
    private int _emptyBeforeDrag, _attempts, _rewards;
    private long _until, _roundUntil;
    private (string Status, int State, string? Area, int? Tier, bool Picker) _lastAction;
    private string _waiting = "duel.needLobby";
    private string Detail => $"mode={job.Category} played={_progress.Played} wins={_progress.Wins} " +
        $"skipped={_map?.SkippedOpponents ?? 0} rewards={_rewards}";

    public void Reset(long releasedAt)
    {
        game.Reset();
        // Reobserve after a pause, retaining the pending drag, replacement or result.
        _until = _roundUntil = 0;
        _attempts = 0;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        _progress.RefreshPeriod();
        if (_progress.Played == 0 && _progress.Finished) return Finish(run, "duel.alreadyDone");
        if (run.Live.GoalIndex != _progress.GoalIndex) run.Update(run.Live with { GoalIndex = _progress.GoalIndex });
        var scene = await game.ObserveAsync(frame, run, cancel, duel: true).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (game.BlockedReason is { } reason) return Stop(run, reason);
        if (game.InterruptionReason == "device.focus")
        {
            _attempts = 0;
            _roundUntil = 0;
            return StepResult.Continue;
        }
        long now = run.NowMs - run.InputWaitMs;
        if (_roundUntil == 0)
        {
            _roundUntil = now + (_playing ? 360000 : 180000);
            _until = _playing ? _roundUntil : now + 30000;
        }
        if (now >= _roundUntil || now >= _until) return Stop(run, _waiting);
        if (scene == null || frame == null || !game.IsCurrent(frame) || frame.Sequence != scene.FrameId ||
            scene.FrameId == run.LastCommandFrame) return StepResult.Continue;
        if (scene.Overlay == "ap.cost" || scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost"))
            return Wait(run, "session.protected", "session.protected");
        if (scene.Overlay != null || scene.InCombat) return Wait(run, "duel.recheck");

        if (scene.Page is "ap.duelVictory" or "ap.duelDefeat") return Settle(scene, run);
        if (scene.Page == "ap.duelForfeit") return Click(scene, run, "duelCancel", "duel.cancel");
        if (scene.Page == "ap.duelReward") return Reward(scene, run);
        if (_claiming && !_receipt && scene.DuelMap?.Claim == null)
            return Wait(run, "duel.map.verifyReward", "reward.noResult");
        if (_receipt) _receipt = _claiming = false;
        if (_settled && scene.DuelMap is { LevelUp: true, Dismiss: { } close })
            return _map == null ? Click(scene, run, close, "duel.map.dismiss") : Navigate(scene, run);
        if (!_playing && scene.Page is "ap.world" or "ap.map" or "ap.region" or "ap.duelCenter" or "ap.duelMap")
            _settled = _metOpponent = false;

        if (_progress.Finished && scene.Page is "ap.world" or "ap.map" or "ap.region" or "ap.duelLobby" or "ap.duelMap" or "ap.duelCenter")
        {
            if (!_options.Claim) return CompleteGoal(run);
            return Navigate(scene, run);
        }
        if (scene.Page is "ap.duelFirst" or "ap.duelBattle")
        {
            if (_map != null && !_metOpponent || _progress.Finished) return Stop(run, "duel.unconfirmed");
            if (!_playing)
            {
                _playing = true;
                _settled = false;
                _until = _roundUntil = now + 360000;
                _waiting = "duel.unconfirmed";
                run.Stage(run.Live with { Status = "duel.playing" }, Detail);
            }
            return scene.Battle is { } battle ? Battle(scene, run, battle) : First(scene, run);
        }
        if (_playing || _progress.Finished) return Wait(run, "duel.waitResult");
        if (scene.Page == "ap.duelLobby" && _map?.TargetName is { } target)
        {
            if (!MatchesOpponent(target, scene)) return Wait(run, "duel.waitOpponent", "duel.map.noNpc");
            _metOpponent = true;
        }
        if (scene.Lineup is { } lineup && (_map == null || _metOpponent)) return Prepare(scene, run, lineup);
        return Navigate(scene, run);
    }

    private StepResult Prepare(Scene scene, RunContext run, DuelLineup lineup)
    {
        if (!lineup.Editing)
        {
            _settled = _editing = false;
            _emptyBeforeDrag = 0;
            if (lineup.Start is { } start) return Click(scene, run, start, "duel.start", 1400);
            if (lineup.Empty > 0 && !_options.Fill) return Stop(run, "duel.needLineup");
            if (_options.Fill && lineup.Edit is { } edit)
            {
                _editing = true;
                return Click(scene, run, edit, "duel.edit");
            }
            return Wait(run, "duel.checkLineup", "duel.needLineup");
        }
        if (!_editing) return Stop(run, "duel.editorManual");
        if (_emptyBeforeDrag > 0 && (lineup.Empty > _emptyBeforeDrag || lineup.Empty < _emptyBeforeDrag - 1))
            return Wait(run, "duel.checkLineup", "duel.needLineup");
        if (lineup.Empty > 0 && lineup.Card is { } card && lineup.Slot is { } slot)
        {
            _emptyBeforeDrag = lineup.Empty;
            return Act(scene, run, new(InputKind.Drag, DurationMs: 350, From: card, To: slot)
                { DragStartHoldMs = 400, DragEndHoldMs = 100 }, "duel.fill", 1400, lineup.Empty);
        }
        // A full team on entry could contain edits made by the user.
        if (lineup.Save is { } save && _emptyBeforeDrag == 1)
            return Click(scene, run, save, "duel.save", 1300);
        return Wait(run, "duel.checkLineup", "duel.needLineup");
    }

    private StepResult First(Scene scene, RunContext run)
    {
        if (scene.Hits.ContainsKey("duelFirstCard")) return Click(scene, run, "duelFirstCard", "duel.pick", 350);
        return Click(scene, run, "duelFirst", "duel.confirm", 850);
    }

    private StepResult Battle(Scene scene, RunContext run, DuelBattle battle)
    {
        if (battle.ReplaceAt is { } replacement)
        {
            if (!_options.Replace || !_replacing) return Wait(run, "duel.waitReplace");
            return Click(scene, run, replacement, "duel.replace", 850);
        }
        if (battle.Placing || battle.Card is not { } card || battle.Energy <= 0 ||
            battle.Active >= 3 && !(_options.Replace && battle.ShouldReplace))
            return Wait(run, "duel.playing");
        _replacing = battle.ShouldReplace;
        return Act(scene, run, new(InputKind.Drag, DurationMs: 320, From: card, To: battle.Target)
            { DragStartHoldMs = 100, DragEndHoldMs = 100 }, "duel.deploy", 1000, battle.Active * 10 + battle.Energy);
    }

    private StepResult Settle(Scene scene, RunContext run)
    {
        if (_playing)
        {
            bool won = scene.Page == "ap.duelVictory";
            _progress.Record(run, won);
            _map?.Record(won);
            _settled = true;
            _playing = _replacing = false;
            _metOpponent = _map?.Rematch == true;
            _roundUntil = 0;
            run.Stage(run.Live with { Status = won ? "duel.won" : "duel.lost", GoalIndex = _progress.GoalIndex }, Detail);
        }
        if (!_settled) return Stop(run, "duel.staleResult");
        bool retry = !_progress.Finished && (_map == null || _map.Rematch);
        return retry ? Click(scene, run, "duelRematch", "duel.rematch", 1600) : Click(scene, run, "duelExit", "duel.exit", 1400);
    }

    private StepResult Reward(Scene scene, RunContext run)
    {
        if (!_claiming && !_settled) return Stop(run, "duel.unconfirmed");
        if (_claiming && !_receipt)
        {
            _receipt = true;
            _rewards++;
            run.Stage("duel.map.received", Detail);
        }
        return Click(scene, run, "duelRewardDismiss", "duel.map.dismiss");
    }

    private static bool MatchesOpponent(string target, Scene scene) =>
        scene.DuelOpponentName is { } name && ChineseText.Simplify(target) == ChineseText.Simplify(name);

    private StepResult Navigate(Scene scene, RunContext run)
    {
        if (scene.Page == "ap.world" && (_map == null || _map.TargetName != null && !_progress.Finished))
        {
            if (!scene.Hits.ContainsKey("duelNpc") || _map?.TargetName is { } target && !MatchesOpponent(target, scene))
                return Wait(run, "duel.waitNpc", "duel.map.noNpc");
            return Act(scene, run, new(InputKind.Tap, game.Settings.Bindings["interact"], 80), "duel.interact", 1300);
        }
        if (_map == null) return Wait(run, "duel.needLobby", "duel.needLobby");
        if (scene.DuelMap is { } region)
        {
            var (point, status) = _map.Decide(region, _progress.Finished);
            if (_map.Exhausted) return CompleteGoal(run);
            if (point == null) return Wait(run, status);
            if (status == "duel.map.claim") _claiming = true;
            return Click(scene, run, point.Value, status, status == "duel.map.teleport" ? 2300 : 950);
        }
        if (scene.Page is "ap.map" or "ap.region")
        {
            game.Navigation.Reset();
            if (!scene.Hits.ContainsKey("duelMapEntry")) return Wait(run, "duel.map.wait");
            return Click(scene, run, "duelMapEntry", "duel.map.open", 1300);
        }
        if (scene.Page == "ap.duelLobby" && _settled)
            return Act(scene, run, new(InputKind.Tap, game.Settings.Bindings["menu"], 60), "duel.exitLobby", 1100);
        if (scene.Page != "ap.world") return Wait(run, "duel.map.wait");
        if (game.Navigation.Go(game, scene, "ap.map", run) == NavigationState.Unavailable)
            return Stop(run, "nav.unavailable");
        return StepResult.Continue;
    }

    private StepResult Click(Scene scene, RunContext run, string hit, string status, int settle = 850) =>
        scene.Hits.TryGetValue(hit, out var area) ? Click(scene, run, area.Center, status, settle) : Wait(run, status);

    private StepResult Click(Scene scene, RunContext run, Pixel point, string status, int settle = 850) =>
        Act(scene, run, new(InputKind.Click, From: point), status, settle);

    private StepResult Act(Scene scene, RunContext run, InputAction action, string status, int settle, int state = 0)
    {
        // Recognition can shift by a few pixels while the same card or button is still visible.
        var key = (status, state, scene.DuelMap?.Area, scene.DuelMap?.Tier, scene.DuelMap?.AreaPicker == true);
        if (key != _lastAction)
        {
            _lastAction = key;
            _attempts = 0;
            _waiting = "duel.unconfirmed";
            if (!_playing) _until = run.NowMs - run.InputWaitMs + 30000;
        }
        if (_attempts >= 3) return Wait(run, _playing ? "duel.playing" : "duel.recheck");
        _attempts++;
        game.Act(run, scene, action, settle);
        run.Stage(run.Live with { Status = status }, $"attempt={_attempts} from={action.From} to={action.To} {Detail}");
        return StepResult.Continue;
    }

    private StepResult Wait(RunContext run, string status, string reason = "duel.unconfirmed")
    {
        _waiting = reason;
        run.Status(status);
        return StepResult.Continue;
    }

    private StepResult CompleteGoal(RunContext run)
    {
        if (_progress.WonRequiredButLost) return Stop(run, "duel.noWin");
        if (DuelProgress.UsesHistory(job) && _progress.GoalIndex < Count) return Stop(run, "duel.periodChanged");
        if (_map?.SkippedOpponents > 0) return Stop(run, "duel.map.skipped");
        return Finish(run, _progress.Finished ? "duel.done" : "duel.map.exhausted");
    }

    private StepResult Stop(RunContext run, string reason)
    {
        if (_progress.Played == 0) return run.Unavailable(reason, Detail);
        run.Fail(reason, Detail);
        return Finish(run, reason, StepResult.Partial);
    }

    private StepResult Finish(RunContext run, string reason, StepResult result = StepResult.Done)
    {
        run.Submit(Spec, OutputField.Actions, _progress.Played);
        run.Submit(Spec, OutputField.Result, reason);
        run.Describe(reason);
        run.Stage(run.Live with { Status = reason, GoalIndex = _progress.GoalIndex }, Detail);
        return result;
    }

    public void Dispose() => game.Dispose();
}
