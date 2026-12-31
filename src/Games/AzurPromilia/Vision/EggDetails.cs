using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed partial class ScreenAnalysis
{
    private async ValueTask EggDetails(CancellationToken token)
    {
        // Japanese uses the Chinese layout pack, but its egg wording has not been verified.
        if (rules.Locale == "ja-JP" || !rules.Products.TryGetValue("eggPrefix", out var prefixes) ||
            hits.Keys.Count(k => k.StartsWith("selectedEgg", StringComparison.Ordinal)) != 1) return;

        var label = Area("eggName");
        var panel = Area("eggLines");
        if (label.Width < 4 || label.Height < 4 || panel.Width < 4 || panel.Height < 4) return;
        string name = await ReadCard(label, 1, token).ConfigureAwait(false);
        string identity = Letters(name);
        void Publish(bool protect)
        {
            hits[protect ? "eggProtected" : "eggAllowed"] = label;
            hits["eggDetail." + identity] = label;
        }

        if (prefixes.Any(p => identity.StartsWith(p, StringComparison.Ordinal)))
        {
            Publish(true);
            return;
        }

        // A fragment of the protected prefix is ambiguous, even with a readable suffix.
        if (!rules.Products.TryGetValue("eggNoun", out var nouns) ||
            !rules.Products.TryGetValue("eggRare", out var rare) ||
            !rules.Products.TryGetValue("eggNormal", out var normal) ||
            !rules.Products.TryGetValue("eggHeading", out var headings)) return;
        bool known = identity.Length >= 3 && nouns.Any(identity.Contains) &&
            !prefixes.Any(p => p.Length > 0 && (identity.Contains(p, StringComparison.Ordinal) ||
                identity[0] == p[0] || identity[0] == p[^1] || identity[1] == p[^1]));
        int count = 0;
        foreach (var row in EggLines(panel))
        {
            string text = await ReadCard(row, 1, token).ConfigureAwait(false);
            bool heading = headings.Any(p => text.StartsWith(p, StringComparison.Ordinal));
            if (heading)
            {
                // Require the physical heading position to agree with every observed trait.
                if (known && Area("eggHeading" + count).Contains(row.Center)) Publish(false);
                return;
            }
            if (!Area("eggTraits").Contains(row.Center)) return;
            identity += "_" + Letters(text);
            if (rare.Any(text.Contains))
            {
                Publish(true);
                return;
            }
            known &= normal.Any(text.Contains) && !rare.Any(word => word.Any(text.Contains));
            count++;
            if (count > 2) return;
        }

        static string Letters(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());
    }

    // Segment before OCR so that an unreadable row still counts, even when the next row reads cleanly.
    private IEnumerable<PixelRect> EggLines(PixelRect panel)
    {
        int start = -1, end = -1;
        for (int y = panel.Y; y <= panel.Bottom; y++)
        {
            int ink = 0;
            if (y < panel.Bottom)
                for (int x = panel.X; x < panel.Right; x++)
                {
                    var (r, g, b) = ColorAt(x, y);
                    if (Math.Min(r, Math.Min(g, b)) < 195) ink++;
                }
            if (y < panel.Bottom && ink >= Math.Max(2, Px(6)))
            {
                if (start < 0) start = y;
                end = y;
            }
            else if (start >= 0 && (y == panel.Bottom || y - end > Px(3)))
            {
                int pad = Px(8);
                yield return new PixelRect(panel.X, start - pad, panel.Width, end - start + 1 + 2 * pad)
                    .Intersect(content);
                start = -1;
            }
        }
    }
}
