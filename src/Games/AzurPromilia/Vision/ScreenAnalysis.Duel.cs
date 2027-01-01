using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed partial record Scene
{
    public DuelLineup? Lineup { get; init; }
    public DuelBattle? Battle { get; init; }
    public DuelRegion? DuelMap { get; init; }
    public string? DuelOpponentName { get; init; }
}

internal sealed partial class ScreenAnalysis
{
    private bool DuelMatches(string key, string text) => rules.Duel.TryGetValue(key, out var word) &&
        TextMatch.Rank(MatchText(TextMatch.Compact(text)), word.Positive, word.Negative, word.Exact) > 0;

    private TextHit? DuelWord(string key, IReadOnlyList<TextHit> words)
    {
        if (!rules.Duel.TryGetValue(key, out var word)) return null;
        var area = Area(word.Area);
        return words.FirstOrDefault(text => area.Contains(text.Bounds.Center) && DuelMatches(key, text.Text));
    }

    private async ValueTask<Scene> ReadBattle(CancellationToken token)
    {
        var hand = Area("duelHand");
        var words = await ReadArea(frame, pixels, hand, false, token).ConfigureAwait(false);
        var battle = DuelBattle.Read(frame, words, DuelMatches, model?.Invoke(), token);
        return Scene("ap.duelBattle") with { Battle = battle };
    }

    private async ValueTask<Scene?> ReadDuel(IReadOnlyList<TextHit> words, bool battleCovered, CancellationToken token)
    {
        TextHit? Find(string key) => DuelWord(key, words);
        bool Has(string key) => Find(key) != null;
        void Hit(string key, TextHit? word)
        {
            if (word != null) hits[key] = word.Bounds;
        }

        // The shared observer owns cost prompts and reconnect screens.
        if (DuelProtected(words, "danger") || DuelProtected(words, "disconnected") || DuelProtected(words, "transportCost"))
            return null;

        if (Has("duelForfeit") && Find("duelCancel") is { } cancel)
        {
            Hit("duelCancel", cancel);
            return Scene("ap.duelForfeit");
        }
        if (battleCovered || Shape("dialogClose") != null) return null;

        var first = Find("duelFirst");
        if (first != null)
        {
            var pick = DuelBattle.FirstPick(frame, words, DuelMatches, model?.Invoke(), token);
            if (pick.Selected) Hit("duelFirst", first);
            if (pick.Card is { } card)
                hits["duelFirstCard"] = new(card.X, card.Y, 1, 1);
            return Scene("ap.duelFirst");
        }

        var defeat = Find("duelRematchLoss");
        var victory = Find("duelRematchWin");
        if (defeat != null && Find("duelExitLoss") is { } exitLoss)
        {
            Hit("duelRematch", defeat);
            Hit("duelExit", exitLoss);
            return Scene("ap.duelDefeat");
        }
        if (victory != null && Find("duelExitWin") is { } exitWin)
        {
            Hit("duelRematch", victory);
            Hit("duelExit", exitWin);
            return Scene("ap.duelVictory");
        }

        if (Has("duelRewardTitle") && Find("duelRewardDismiss") is { } dismiss)
        {
            Hit("duelRewardDismiss", dismiss);
            return Scene("ap.duelReward");
        }

        var lineup = DuelLineup.Read(frame, words, DuelMatches, model?.Invoke(), token);
        if (lineup != null)
        {
            if (lineup.Editing) return Scene("ap.duelEditor") with { Lineup = lineup };
            var name = await ReadDuelName(Area("duelLobbyName"), token).ConfigureAwait(false);
            return Scene("ap.duelLobby") with { Lineup = lineup, DuelOpponentName = name?.Text };
        }
        var region = await DuelRegion.ReadAsync(frame, words, DuelMatches,
            (box, ct) => ReadArea(frame, pixels, box, true, ct), token).ConfigureAwait(false);
        if (region != null)
            return Scene(region.Enter != null ? "ap.duelCenter" : "ap.duelMap") with { DuelMap = region };

        return null;
    }

    private bool DuelProtected(IReadOnlyList<TextHit> words, string key)
    {
        if (!rules.Words.TryGetValue(key, out var rule)) return false;
        var area = Area(rule.Area);
        return words.Any(word => area.Contains(word.Bounds.Center) &&
            TextMatch.Rank(MatchText(TextMatch.Compact(word.Text)), rule.Positive, rule.Negative, rule.Exact) > 0);
    }

    private ValueTask<TextHit?> DuelNpc(CancellationToken token) => rules.Duel.TryGetValue("duelNpc", out var rule)
        ? ReadDuelName(Area(rule.Area), token, rule) : ValueTask.FromResult<TextHit?>(null);

    private async ValueTask<TextHit?> ReadDuelName(PixelRect crop, CancellationToken token, TextRule? npcRule = null)
    {
        if (crop.Width < 2 || crop.Height < 2) return null;

        TextHit? FindName(IReadOnlyList<TextHit> words)
        {
            TextHit? result = null;
            foreach (var line in InteractionRows.Lines(words, crop))
            {
                if (line.Score < .8) continue;
                string name = MatchText(line.Text);
                if (npcRule != null)
                {
                    if (!DuelMatches("duelNpc", name)) continue;
                    string? title = Array.Find(npcRule.Positive, term => name.StartsWith(term, StringComparison.Ordinal));
                    if (title == null || name.Length <= title.Length || name[title.Length] is not ('·' or '・' or '•' or ':' or '：' or '．'))
                        continue;
                    name = name[(title.Length + 1)..];
                }
                if (name.Length < 2 || !name.All(char.IsLetter)) continue;
                if (result != null) return null;
                result = line with { Text = name };
            }
            return result;
        }

        var local = model?.Invoke()?.Read(pixels, crop, token, singleLine: npcRule == null);
        if (local is { Count: > 0 }) return FindName(local);
        return FindName(await readText(frame, crop, rules.Locale, token).ConfigureAwait(false));
    }
}
