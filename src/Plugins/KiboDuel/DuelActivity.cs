using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Base;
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
    private bool _playing, _settled, _metOpponent;
    private bool _editing, _claiming, _receipt;
    private int _emptyBeforeDrag, _attempts, _rewards;
    private DuelBattle? _deployment;
    private long _until, _roundUntil, _approachAt, _interactAt, _retryDeployAt;
    private int _searchTurns, _steps;
    private bool _launched;
    private (string Status, int State, string? Area) _lastAction;
    private string _waiting = "duel.needLobby";
    private string Detail => $"mode={job.Category} played={_progress.Played} wins={_progress.Wins} " +
        $"skipped={_map?.SkippedOpponents ?? 0} rewards={_rewards}";

    public void Reset(long releasedAt)
    {
        game.Reset();
        _map?.EndTeleport();
        // Reobserve after a pause, retaining the pending drag, replacement or result.
        _until = _roundUntil = _approachAt = 0;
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
        long now = run.NowMs - run.InputWaitMs;
        if (game.InterruptionReason == "device.focus")
        {
            // A short focus loss during travel keeps the original confirmation deadline.
            if (_map?.AwaitingTeleport == true && now < _until) return StepResult.Continue;
            _map?.EndTeleport();
            _attempts = 0;
            _roundUntil = _approachAt = 0;
            return StepResult.Continue;
        }
        if (_roundUntil == 0)
        {
            if (_lastAction.Status == "duel.map.waitSelection") _lastAction = default;
            _roundUntil = now + (_playing ? 360000 : 180000);
            _until = _playing ? _roundUntil : now + 30000;
        }
        if (now >= _roundUntil || now >= _until) return Stop(run, _waiting);
        if (scene == null && _playing && run.Live.Page == "ap.unknown" && run.Live.Status.StartsWith("duel.", StringComparison.Ordinal))
            return Wait(run, "duel.waitBattle");
        if (scene == null || frame == null || !game.IsCurrent(frame) || frame.Sequence != scene.FrameId ||
            scene.FrameId == run.LastCommandFrame) return StepResult.Continue;
        if (scene.Overlay == "ap.cost" || scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost"))
        {
            _map?.EndTeleport();
            return Wait(run, "session.protected", "session.protected");
        }
        // The ordinary map can appear briefly between the travel request and the world.
        if (_map?.AwaitingTeleport == true && scene.Page is "ap.map" or "ap.region")
            return Wait(run, "duel.map.arriving", "duel.map.teleportUnconfirmed");
        if (scene.DuelMap == null && scene.Overlay != "ap.unknown") _map?.EndTeleport();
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

        if (_map?.Exhausted == true) return LeaveMap(scene, run);
        if (_progress.Finished && scene.Page is "ap.world" or "ap.map" or "ap.region" or "ap.duelLobby" or "ap.duelMap" or "ap.duelCenter")
        {
            if (_map == null) return CompleteGoal(run);
            if (!_options.Claim) return LeaveMap(scene, run);
            return Navigate(scene, run);
        }
        if (scene.Page is "ap.duelFirst" or "ap.duelBattle")
        {
            if (_map != null && !_metOpponent || _progress.Finished) return Stop(run, "duel.unconfirmed");
            if (!_playing)
            {
                _playing = true;
                _settled = false;
                _roundUntil = now + 360000;
                _waiting = "duel.unconfirmed";
                run.Stage(run.Live with { Status = "duel.playing" }, Detail);
            }
            _until = _roundUntil;
            return scene.Battle is { } battle ? Battle(scene, run, battle) : First(scene, run);
        }
        if (_playing && scene.Page is "ap.world" or "ap.duelLobby" or "ap.duelMap" or "ap.duelCenter")
        {
            // A user may already have left the result screen during a pause.
            _until = Math.Min(_until, now + 30000);
            return Wait(run, "duel.waitResult", "duel.missedResult");
        }
        if (_playing || _progress.Finished) return Wait(run, "duel.waitResult");
        if (scene.Page == "ap.duelLobby" && _map is { HasTarget: true })
        {
            if (DifferentOpponent(scene) || !_metOpponent && _lastAction.Status != "duel.interact" &&
                (scene.DuelOpponentName == null || _map.TargetName == null))
                return Wait(run, "duel.waitOpponent", "duel.map.noNpc");
            _map.LearnName(scene.DuelOpponentName);
            _metOpponent = true;
        }
        if (scene.Lineup is { } lineup && (_map == null || _metOpponent)) return Prepare(scene, run, lineup);
        if (scene.Page == "ap.world" && (_map == null || _map.HasTarget))
            return await Approach(scene, frame, run, now, cancel).ConfigureAwait(false);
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
        if (scene.Hits.TryGetValue("duelFirstCard", out var card)) return Click(scene, run, card.Center, "duel.pick", 350);
        if (scene.Hits.TryGetValue("duelFirst", out var confirm)) return Click(scene, run, confirm.Center, "duel.confirm", 850);
        return Wait(run, "duel.waitFirst");
    }

    private static string BattleDetail(DuelBattle battle) =>
        $"active={battle.Active} energy={battle.Energy} hand={battle.HandCount} card={battle.CardRule ?? "auto"} " +
        $"advantage={battle.Advantage} weak={battle.WeakSlot}";

    private StepResult Battle(Scene scene, RunContext run, DuelBattle battle)
    {
        if (battle.ReplacementOpen)
        {
            if (!_options.Replace && _deployment == null) return Wait(run, "duel.waitReplace");
            // Judge the current portrait rings again. A normal summon can also open this panel
            // if the field count was occluded. The PC prompt uses the literal number keys.
            bool cancel = _lastAction.Status == "duel.keepLineup" || _lastAction.Status == "duel.replace" && _attempts >= 3;
            bool replace = !cancel && _options.Replace && !battle.Advantage && _deployment?.Advantage != true &&
                battle is { WeakSlot: >= 1 and <= 3, ReplaceAt: not null };
            string key = replace ? battle.WeakSlot.ToString() : game.Settings.Bindings["menu"];
            return Act(scene, run, new(InputKind.Tap, key, 80),
                replace ? "duel.replace" : "duel.keepLineup", 850);
        }
        if (battle.Placing) return Wait(run, "duel.verifyDeploy");
        if (run.NowMs < _retryDeployAt) return Wait(run, "duel.recheck");

        // Only a fresh observation can retire a deployment. A hidden count is not zero.
        if (_deployment is { } before)
        {
            bool changed = battle.HandCount > 0 && battle.HandCount < before.HandCount ||
                battle.Energy >= 0 && battle.Energy < before.Energy || before.Active >= 0 && battle.Active > before.Active;
            if (changed) run.Stage("duel.fieldChanged", BattleDetail(battle));
            // A recharge or a new vacancy is another chance to play, even if the drag failed.
            bool vacancy = battle.Active is >= 0 and < 3 && (before.Active < 0 || battle.Active < before.Active);
            if (changed || _lastAction.Status == "duel.replace" || battle.Energy > before.Energy || vacancy)
            {
                _deployment = null;
                _attempts = 0;
            }
        }
        if (battle.Active >= 3 && !(_options.Replace && battle.ShouldReplace))
            return Wait(run, battle.Advantage ? "duel.leading" : "duel.fieldFull");
        // Six remaining cards in an eight-card lineup leave room for at least one summon.
        if (battle.Active < 0 && battle.HandCount < 6) return Wait(run, "duel.waitField");
        if (battle.Energy <= 0) return Wait(run, "duel.waitEnergy");
        if (battle.Card is not { } card) return Wait(run, "duel.waitHand");
        return Act(scene, run, new(InputKind.Drag, DurationMs: 320, From: card, To: battle.Target)
            { DragStartHoldMs = 100, DragEndHoldMs = 100 }, "duel.deploy", 1000, battle.HandCount);
    }

    private StepResult Settle(Scene scene, RunContext run)
    {
        if (_playing)
        {
            bool won = scene.Page == "ap.duelVictory";
            _progress.Record(run, won);
            _map?.Record(won);
            _settled = true;
            _playing = false;
            _deployment = null;
            _retryDeployAt = 0;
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
            _map?.RewardReceived();
            _rewards++;
            run.Stage("duel.map.received", Detail);
        }
        return Click(scene, run, "duelRewardDismiss", "duel.map.dismiss");
    }

    private bool DifferentOpponent(Scene scene) => _map?.TargetName is { } target &&
        scene.DuelOpponentName is { } name && ChineseText.Simplify(target) != ChineseText.Simplify(name);

    private async ValueTask<StepResult> Approach(Scene scene, Frame frame, RunContext run, long now, CancellationToken cancel)
    {
        // An interaction row is actionable even in flight. Stop navigating as soon as it appears.
        bool other = DifferentOpponent(scene);
        if (!other && scene.Hits.ContainsKey("duelNpc"))
        {
            _map?.LearnName(scene.DuelOpponentName);
            return Act(scene, run, new(InputKind.Tap, game.Settings.Bindings["interact"], 80), "duel.interact", 1300);
        }
        if (scene.Hits.ContainsKey("duelUnselected")) return Wait(run, "duel.chooseInteraction", "duel.map.noNpc");
        if (_map == null || _lastAction.Status == "duel.interact" && now - _interactAt < 3500)
            return Wait(run, "duel.waitNpc", _map == null ? "duel.needLobby" : "duel.map.noNpc");

        // Give the approach its own budget starting on the first world frame, after loading.
        if (_approachAt == 0)
        {
            _approachAt = now;
            _until = now + 60000;
            _searchTurns = _steps = 0;
            _launched = scene.Flying;
        }
        _waiting = "duel.map.noNpc";
        if (!game.Foreground) return Wait(run, "device.focus", _waiting);
        if (other || !scene.Hits.TryGetValue("duelGuide", out var guide))
        {
            // Allow the NPC to render, then look around without travelling on a stale bearing.
            if (scene.MiniMap == null || now - _approachAt < 1500 || _searchTurns >= 12)
                return Wait(run, "duel.waitNpc", _waiting);
            _searchTurns++;
            game.TurnToward(run, scene, 30, 400);
            run.Status("duel.findNpc");
            return StepResult.Continue;
        }

        var view = frame.Content;
        double offset = (guide.Center.X - view.Center.X) / (double)view.Width;
        if (Math.Abs(offset) > .065)
        {
            game.TurnToward(run, scene, offset * 75, 300);
            run.Status("duel.faceNpc");
            return StepResult.Continue;
        }
        double height = (guide.Center.Y - view.Y) / (double)view.Height;
        if (!_launched && scene.MiniMap != null && !scene.Mounted && (height < .34 || _steps >= 3))
        {
            _launched = true;
            run.Status("duel.flyNpc");
            await TakeoffTiming.LaunchAsync(game, frame, scene, run, cancel).ConfigureAwait(false);
            return StepResult.Continue;
        }
        if (_steps >= 22) return Wait(run, "duel.waitNpc", _waiting);
        _steps++;
        // Short taps expire before the next observation. Read the badge again after each move.
        bool descend = scene.Flying && height > .59;
        string binding = descend ? "descend" : "forward";
        int duration = scene.Flying ? 180 : 320;
        if (_lastAction.Status == "duel.interact") _lastAction = default;
        game.Act(run, scene, new(InputKind.Tap, game.Settings.Bindings[binding], duration, ForegroundOnly: true), duration + 160);
        run.Status(descend ? "duel.descendNpc" : "duel.approachNpc");
        return StepResult.Continue;
    }

    private StepResult LeaveMap(Scene scene, RunContext run)
    {
        if (scene.Page is "ap.world" or "ap.map" or "ap.region") return CompleteGoal(run);
        if (scene.DuelMap?.Dismiss is { } close) return Click(scene, run, close, "duel.map.dismiss");
        if (scene.Page is "ap.duelMap" or "ap.duelCenter" or "ap.duelLobby")
            return Act(scene, run, new(InputKind.Tap, game.Settings.Bindings["menu"], 60), "duel.map.leave", 1100);
        return Wait(run, "duel.map.leave");
    }

    private StepResult Navigate(Scene scene, RunContext run)
    {
        if (_map == null) return Wait(run, "duel.needLobby", "duel.needLobby");
        if (scene.DuelMap is { } region)
        {
            var (point, status) = _map.Decide(region, _progress.Finished);
            if (_map.Exhausted) return LeaveMap(scene, run);
            if (status == "duel.map.waitSelection")
            {
                // The player owns the list and the area drawer. Wait up to two minutes for a choice.
                if (_lastAction.Status != status)
                {
                    _lastAction = (status, 0, null);
                    _until = run.NowMs - run.InputWaitMs + 120000;
                }
                return Wait(run, status, "duel.map.noTeleport");
            }
            if (point == null) return Wait(run, "duel.map.wait", status);
            if (status == "duel.map.claim") _claiming = true;
            bool traveling = status is "duel.map.teleport" or "duel.map.confirmTeleport";
            return Click(scene, run, point.Value, status, traveling ? 2300 : 950);
        }
        if (scene.Page is "ap.map" or "ap.region")
        {
            game.Navigation.Reset();
            if (!scene.Hits.ContainsKey("duelMapEntry")) return Wait(run, "duel.map.wait", "duel.map.noEntry");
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
        var key = (status, state, scene.DuelMap?.Area);
        if (key != _lastAction)
        {
            _lastAction = key;
            _attempts = 0;
            if (!_playing) _until = run.NowMs - run.InputWaitMs + 30000;
        }
        _waiting = status switch
        {
            "duel.map.teleport" or "duel.map.confirmTeleport" => "duel.map.teleportUnconfirmed",
            "duel.interact" => "duel.map.noNpc",
            _ => "duel.unconfirmed"
        };
        if (_attempts >= 3) return Wait(run, status == "duel.deploy" ? "duel.verifyDeploy" : "duel.recheck", _waiting);
        _attempts++;
        game.Act(run, scene, action, settle);
        if (status == "duel.interact") _interactAt = run.NowMs - run.InputWaitMs;
        if (status == "duel.deploy") _deployment = scene.Battle;
        if (status == "duel.keepLineup")
        {
            // A cancelled drag cannot be a successful summon. Let the obscured field settle
            // before reassessing it so a flickering team strip cannot cause a drag/Escape loop.
            _deployment = null;
            _retryDeployAt = run.NowMs + 6000;
        }
        if (status == "duel.map.teleport" && scene.DuelMap is { } detail)
        {
            _map?.BeginTeleport(detail);
            _approachAt = 0;
            if (_attempts == 1) _roundUntil = run.NowMs - run.InputWaitMs + 180000;
        }
        else if (status != "duel.map.confirmTeleport") _map?.EndTeleport();
        string observed = scene.DuelMap switch
        {
            { TeleportPrompt: { } prompt } => $"destination={prompt.DestinationArea ?? "target"} ",
            { } region => $"area={region.Area} named={region.OpponentName != null} ",
            _ => scene.Battle is { } battle ? BattleDetail(battle) + " " : ""
        };
        run.Stage(run.Live with { Status = status }, $"attempt={_attempts} from={action.From} to={action.To} {observed}{Detail}");
        return StepResult.Continue;
    }

    private StepResult Wait(RunContext run, string status, string reason = "duel.unconfirmed")
    {
        _waiting = _map?.AwaitingTeleport == true && reason == "duel.unconfirmed"
            ? "duel.map.teleportUnconfirmed" : reason;
        run.Status(status);
        return StepResult.Continue;
    }

    private StepResult CompleteGoal(RunContext run)
    {
        if (_progress.WonRequiredButLost) return Stop(run, "duel.noWin");
        if (DuelProgress.UsesHistory(job) && _progress.GoalIndex < Count) return Stop(run, "duel.periodChanged");
        if (_map?.SkippedOpponents > 0) return Stop(run, "duel.map.skipped");
        return Finish(run, "duel.done");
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
