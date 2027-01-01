using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.KiboDuel;

internal sealed class DuelMap(DuelOptions options)
{
    private readonly HashSet<string> _retired = [];
    private readonly HashSet<(string Area, int Tier)> _finishedTiers = [];
    private readonly HashSet<string> _finishedAreas = [];
    private readonly HashSet<string> _rewardAreas = [];
    private string? _opponent;
    private int _losses;

    public bool Exhausted { get; private set; }
    public bool Rematch { get; private set; }
    public int SkippedOpponents { get; private set; }
    public string? TargetName { get; private set; }

    // The activity calls this once per confirmed result, including each rematch.
    public void Record(bool won)
    {
        if (_opponent == null) return;
        _losses = won ? 0 : _losses + 1;
        Rematch = !won && _losses < options.LossLimit;
        if (Rematch) return;
        if (!won) SkippedOpponents++;
        _retired.Add(_opponent);
        _opponent = null;
        TargetName = null;
    }

    public (Pixel? Point, string Status) Decide(DuelRegion region, bool rewardsOnly = false)
    {
        // A region level can unlock opponents in another region.
        if (region.LevelUp)
        {
            _finishedTiers.Clear();
            _finishedAreas.Clear();
        }
        var finished = rewardsOnly ? _rewardAreas : _finishedAreas;
        Exhausted = false;
        if (region.Enter is { } enter) return (enter, "duel.map.enter");
        if (options.Claim && region.Claim is { } claim) return (claim, "duel.map.claim");
        if (region.AreaPicker && finished.Contains(region.Area))
        {
            var next = region.Areas.FirstOrDefault(area => !finished.Contains(area.Id));
            if (next != null) return (next.Point, "duel.map.area");
            Exhausted = true;
            return (null, "duel.map.exhausted");
        }
        if (region.Dismiss is { } dismiss) return (dismiss, "duel.map.dismiss");
        if (options.Claim && region.Reward is { } reward) return (reward, "duel.map.reward");
        if (region.Area.Length == 0 || region.Opponents.Length == 0) return (null, "duel.map.wait");

        // Remember the opponent from the open detail panel, never from an attempted click.
        bool Available(DuelOpponent opponent) => !opponent.Defeated && !_retired.Contains(opponent.Id);
        if (region.Opponents.FirstOrDefault(o => o.Selected) is { } selected)
        {
            if (rewardsOnly || !Available(selected)) return (selected.Point, "duel.map.dismiss");
            if (region.Teleport == null || selected.Name == null) return (null, "duel.map.wait");
            if (selected.Id != _opponent)
            {
                _losses = 0;
                Rematch = false;
            }
            _opponent = selected.Id;
            TargetName = selected.Name;
            return (region.Teleport, "duel.map.teleport");
        }
        // Only retire the page just inspected. An unchanged frame must propose the same destination.
        if (!rewardsOnly)
        {
            if (region.Opponents.FirstOrDefault(Available) is { } opponent)
                return (opponent.Point, "duel.map.select");
            _finishedTiers.Add((region.Area, region.Tier));
            foreach (var tier in region.Tiers)
                if (int.TryParse(tier.Id, out int level) && !_finishedTiers.Contains((region.Area, level)))
                    return (tier.Point, "duel.map.tier");
        }
        if (region.SwitchArea is not { } picker) return (null, "duel.map.wait");
        finished.Add(region.Area);
        return (picker, "duel.map.area");
    }
}
