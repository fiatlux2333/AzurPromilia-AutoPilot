using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.KiboDuel;

public sealed partial class DuelActivity
{
    private DuelBattle? _deployment, _cancelled;
    private string? _firstCard;
    private int _vacancy = -1;
    private long _vacancyFrame = -1;
    private readonly List<string> _opening = [];

    private void ResetBattle()
    {
        _deployment = _cancelled = null;
        _firstCard = null;
        _opening.Clear();
        _vacancy = -1;
    }

    private static string BattleDetail(DuelBattle battle) =>
        $"active={battle.Active} bars={battle.BarCount} reserve={battle.ReserveActive} energy={battle.Energy} " +
        $"hand={battle.HandCount} lead={battle.ScoreDelta} rings={battle.RingCount} hp={battle.MinHealthPercent} " +
        $"weak={battle.WeakSlot} visible={(int?)battle.VisibleCards ?? -1}";

    private static string Intent(DuelBattle before) => before.ShouldReplace ? "replace" : "fill";

    private string ActionDetail(Scene scene, string status)
    {
        if (scene.Page == "ap.duelFirst")
            return $"card={scene.DuelFirstRule ?? "auto"} slot={scene.DuelFirstSlot} visible={(int)scene.DuelFirstVisible} ";
        if (scene.Battle is not { } battle) return "";
        var source = _deployment ?? battle;
        return $"card={source.CardRule ?? "auto"} intent={Intent(source)} reason={_decision} " +
            $"slot={(status == "duel.replace" ? battle.WeakSlot : 0)} {BattleDetail(battle)} ";
    }

    // A successful request is not proof of entry. Associate a name only with a matching
    // change of hand and field, and reject the inference if the name is still visible.
    private void Entry(RunContext run, DuelBattle after, string? card, string evidence)
    {
        var id = DuelBattle.CardIdentity(card);
        bool contradicted = id != DuelCards.None && (after.VisibleCards.GetValueOrDefault() & id) != 0;
        string inferred = id == DuelCards.None || contradicted ? "unknown" : card!;
        if (_opening.Count < 3) _opening.Add(inferred);
        run.Stage("duel.entry", $"inferred={inferred} evidence={evidence} opening={string.Join(',', _opening)} {BattleDetail(after)}");
    }

    private void CheckDeployment(RunContext run, DuelBattle after)
    {
        if (_firstCard is { } first && after.HandCount > 0)
        {
            if (after is { HandCount: 7, Active: 1 }) Entry(run, after, first, "first+field");
            else if (after.Active < 1 && after.Card == null) return;
            else _opening.Add("unknown");
            _firstCard = null;
        }
        if (_deployment is not { } before) return;
        if (_lastAction.Status == "duel.keepLineup")
        {
            _deployment = null;
            return;
        }
        bool consumed = after.HandCount == before.HandCount - 1 && after.HandCount > 0;
        bool spent = after.Energy >= 0 && after.Energy < before.Energy;
        bool added = before.Active >= 0 && after.Active == before.Active + 1;
        bool replaced = _lastAction.Status == "duel.replace" && after.Active == 3;
        if (consumed || spent || added)
        {
            run.Stage("duel.fieldChanged", $"card={before.CardRule ?? "auto"} intent={Intent(before)} " +
                $"consumed={consumed} spent={spent} added={added} {BattleDetail(after)}");
            if (consumed && (added || spent))
                Entry(run, after, before.CardRule, added ? "hand+field" : replaced ? "hand+energy+replace" : "hand+energy");
        }
        bool vacancy = after.Active is >= 0 and < 3 && (before.Active < 0 || after.Active < before.Active);
        if (consumed || spent || added || after.Energy > before.Energy || vacancy)
        {
            _deployment = null;
            _attempts = 0;
        }
    }

    private static string FieldDecision(DuelBattle battle, bool replace)
    {
        if (battle.Placing) return "duel.verifyDeploy";
        if (battle.Active == 3)
        {
            if (battle.Advantage) return "duel.leading";
            if (!replace) return "duel.replaceOff";
            if (battle.ReplacementOpen)
            {
                if (battle.RingCount < 3) return "duel.waitRings";
                return battle.ReplaceAt != null && battle.WeakSlot is >= 1 and <= 3 ? "duel.replace" : "duel.healthy";
            }
            if (battle.BarCount < 3 || battle.WeakSlot == 0) return "duel.waitHealth";
            if (battle.Energy > 0 && battle.HandCount > 0 && !battle.ShouldReplace) return "duel.healthy";
        }
        if (battle.Active < 0 && battle.HandCount < 6) return "duel.waitField";
        if (battle.Energy <= 0) return "duel.waitEnergy";
        if (battle.Card == null) return "duel.waitHand";
        return battle.ShouldReplace ? "duel.replace" : "duel.deploy";
    }

    private string? _decision;

    private StepResult Battle(Scene scene, RunContext run, DuelBattle battle)
    {
        _decision = FieldDecision(battle, _options.Replace);
        if (battle.ReplacementOpen)
        {
            _vacancy = -1;
            if (_deployment == null) return Wait(run, "duel.waitReplace");
            if (!_deployment.ShouldReplace) _decision = "duel.unexpectedFull";
            else if (_lastAction.Status == "duel.keepLineup" || _lastAction.Status == "duel.replace" && _attempts >= 3)
                _decision = "duel.keepLineup";
            bool replace = _decision == "duel.replace";
            string key = replace ? battle.WeakSlot.ToString() : game.Settings.Bindings["menu"];
            return Act(scene, run, new(InputKind.Tap, key, 80), replace ? "duel.replace" : "duel.keepLineup", 850);
        }
        if (battle.Placing) return Wait(run, "duel.verifyDeploy");
        CheckDeployment(run, battle);
        if (battle.Active == 3 && _cancelled is { ShouldReplace: false }) _cancelled = null;
        if (battle.Active < 0 || battle.Active == 3 || battle.HandCount >= 6) _vacancy = -1;
        if (_decision is "duel.deploy" or "duel.replace" && battle.Card is { } card)
        {
            if (!CanDeploy(scene.FrameId, battle)) return Wait(run, _decision);
            return Act(scene, run, new(InputKind.Drag, DurationMs: 320, From: card, To: battle.Target)
                { DragStartHoldMs = 100, DragEndHoldMs = 100 }, "duel.deploy", 1000, battle.HandCount);
        }
        if (run.Live.Status != _decision)
            run.Stage(run.Live with { Status = _decision }, BattleDetail(battle));
        return StepResult.Continue;
    }

    private bool CanDeploy(long frame, DuelBattle battle)
    {
        // The open panel proved that a vacancy reading was wrong. A timer alone cannot
        // make the same reading actionable. Wait for a different field or weak unit.
        if (_cancelled is { } prior && prior.HandCount == battle.HandCount && prior.Active == battle.Active &&
            (!battle.ShouldReplace || prior.WeakSlot == battle.WeakSlot && battle.MinHealthPercent > prior.MinHealthPercent - 10))
        {
            _decision = "duel.keepField";
            return false;
        }
        if (!battle.ShouldReplace && battle.HandCount <= 5)
        {
            if (_vacancy != battle.Active || _vacancyFrame == frame)
            {
                _vacancy = battle.Active;
                _vacancyFrame = frame;
                _decision = "duel.waitField";
                return false;
            }
        }
        _cancelled = null;
        return true;
    }
}
