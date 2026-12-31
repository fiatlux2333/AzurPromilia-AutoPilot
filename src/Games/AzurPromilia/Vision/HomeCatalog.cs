using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed partial class ScreenAnalysis
{
    private async ValueTask Catalog(string module, CancellationToken token)
    {
        if (!rules.Products.TryGetValue(module, out var names)) return;
        if (module != "textile")
        {
            string tab = module == "cook" ? "allTab" : "goodsTab";
            if (!hits.ContainsKey(tab)) await RecognizeText("productionTabs", token).ConfigureAwait(false);
            // Cooking hides Recent when there is no history. The first tab then shifts to the right.
            int first = content.Center.X - Px(402);
            int ink = 0;
            for (int dx = -18; dx <= 18; dx += 2)
            for (int dy = -14; dy <= 14; dy += 2)
                if (ColorAt(first + Px(dx), content.Y + Px(180 + dy)).G < 175) ink++;
            if (!hits.TryGetValue(tab, out var label))
                label = PointAt(content.Center.X + Px(module == "craft" ? -44 : ink > 20 ? -257 : -335), content.Y + Px(218));
            hits["catalogTab"] = label;
            int gold = 0;
            for (int dx = -18; dx <= 18; dx += 2)
            for (int dy = -14; dy <= 14; dy += 2)
            {
                var (r, g, b) = ColorAt(label.Center.X + Px(dx), content.Y + Px(180 + dy));
                if (r > 195 && r - g > 30 && g - b > 38) gold++;
            }
            if (gold < 12) return;
            hits["tabReady"] = label;
        }

        var grid = hits["catalog"] = Area(module == "textile" ? "smeltRecipes" : "catalog");
        var words = await ReadArea(frame, pixels, grid, true, token).ConfigureAwait(false);

        string Clean(string text) => MatchText(TextMatch.Compact(text)).Replace('（', '(').Replace('）', ')');
        // Two matching labels in different columns establish the five-column grid even when other text wraps.
        List<int> origins = [];
        int[] layout = module == "craft" && hits.ContainsKey("studioTitle")
            ? [0,1,2,3,4,5,6,7,12,8,9,13,14,15,16,17,18,19,20,21,22,23,10,11]
            : Enumerable.Range(0, hits.ContainsKey("benchTitle") ? 12 : hits.ContainsKey("potTitle") ? 40 : names.Length).ToArray();
        foreach (var word in words)
        {
            string name = Clean(word.Text);
            int id = Array.IndexOf(names, name);
            if (id < 0 && name.Length > 0)
            {
                var next = words.FirstOrDefault(w => Math.Abs(w.Bounds.Center.X - word.Bounds.Center.X) < Px(45) &&
                    w.Bounds.Center.Y > word.Bounds.Center.Y + Px(10) && w.Bounds.Center.Y < word.Bounds.Center.Y + Px(30));
                if (next != null) id = Array.IndexOf(names, name + Clean(next.Text));
            }
            if (id < 0) continue;
            int y = word.Bounds.Center.Y - (module == "textile" ? 0 : Px(52));
            if (y > grid.Y + Px(6)) hits["recipe" + id] = PointAt(word.Bounds.Center.X, y);
            int slot = Array.IndexOf(layout, id);
            if (slot >= 0 && module != "textile" && Math.Abs(word.Bounds.Center.X - content.Center.X - Px(-370 + 127 * (slot % 5))) < Px(45))
                origins.Add(y - Px(156 * (slot / 5)));
        }
        int? confirmedOrigin = null;
        if (module == "textile")
        {
            bool shop = hits.ContainsKey("weaverTitle");
            hits["recipe0"] = PointAt(content.Center.X + Px(shop ? 48 : -296), content.Y + Px(250));
            if (shop) hits["recipe1"] = PointAt(content.Center.X - Px(296), content.Y + Px(250));
            // Sample the plain background above the label, away from the cloth and selection outline.
            for (int i = 0; i < (shop ? 2 : 1); i++)
            {
                var card = hits["recipe" + i];
                int bright = 0;
                for (int x = -112; x <= -48; x += 4)
                    bright += ColorAt(card.Center.X + Px(x), card.Center.Y - Px(24)).G;
                if (bright < 17 * 200) hits["dimmed" + i] = card;
            }
        }
        else if (origins.Count >= 2)
        {
            int origin = origins.Order().ElementAt(origins.Count / 2);
            int aligned = origins.Count(y => Math.Abs(y - origin) < Px(14));
            if (aligned >= 2)
            {
                if (aligned * 2 > origins.Count) confirmedOrigin = origin;
                for (int i = 0; i < layout.Length; i++)
                {
                    int y = origin + Px(156 * (i / 5));
                    if (y > grid.Y + Px(12) && y < grid.Bottom - Px(12))
                        hits.TryAdd("recipe" + layout[i], PointAt(content.Center.X + Px(-370 + 127 * (i % 5)), y));
                }
            }
        }
        if (module is "cook" or "craft") CatalogScroll(grid, confirmedOrigin, layout.Length);
        var product = Area("product");
        var detail = await ReadArea(frame, pixels, product, true, token).ConfigureAwait(false);
        string selected = Clean(string.Concat(detail.Select(w => w.Text)));
        int match = Array.FindIndex(names, n => selected.EndsWith(n, StringComparison.Ordinal));
        if (match < 0)
        {
            selected = Clean(await ReadCard(product, 1, token).ConfigureAwait(false));
            match = Array.FindIndex(names, n => selected.EndsWith(n, StringComparison.Ordinal));
        }
        if (match >= 0) hits["metal" + match] = product;
        CheckMaterial(Area("millMaterial"));
        CheckMaterial(Area("secondMaterial"));
        if (module == "cook")
        {
            CheckMaterial(Area("thirdMaterial"));
            CheckMaterial(Area("fourthMaterial"));
        }
        if (module == "cook") await RecognizeText("qualityToggle", token).ConfigureAwait(false);
        foreach (string key in new[] { "minimum", "maximum", "plus", "minus" })
        {
            var point = Area(key).Center;
            hits[key] = PointAt(point.X, point.Y - (module == "cook" ? Px(18) : 0));
        }
        string amount = module == "cook" ? "cookAmount" : "amount";
        await RecognizeText(amount, token).ConfigureAwait(false);
        CheckOne(Area(amount));
        if (!hits.Keys.Any(k => k.StartsWith("amount.", StringComparison.Ordinal)))
            HomeLine(await ReadCard(Area(amount), 1, token).ConfigureAwait(false), Area(amount), amount);
    }

    private void CatalogScroll(PixelRect grid, int? origin, int slots)
    {
        if (ScrollThumb("catalog", content.Center.X + Px(241), content.Y + Px(264), content.Y + Px(923),
            Px(50), Px(1), out bool emptyTrack)) return;
        if (origin is not int row || slots == 0) return;
        bool Visible(int y) => y >= grid.Y + Px(68) && y <= grid.Bottom - Px(68);
        if (Visible(row)) hits["catalogTop"] = grid;
        // A broken or obscured thumb cannot establish the end of the list.
        if (!emptyTrack) return;
        if (Visible(row + Px(156 * ((slots - 1) / 5)))) hits["catalogBottom"] = grid;
    }

    private bool ScrollThumb(string key, int x, int top, int bottom, int minLength, int tolerance, out bool emptyTrack)
    {
        // The four-pixel thumb is darker than the recessed track. Its length changes during overscroll.
        int first = bottom, end = top, count = 0, blank = 0;
        for (int y = top; y < bottom; y++)
        {
            int g = (ColorAt(x - 1, y).G + ColorAt(x, y).G) / 2;
            int left = ColorAt(x - Px(5), y).G, right = ColorAt(x + Px(4), y).G;
            if (g >= 200 && Math.Abs(left - g) <= 8 && Math.Abs(right - g) <= 8) blank++;
            if (g is < 165 or > 190 || Math.Min(left, right) - g < 25) continue;
            if (count++ == 0) first = y;
            end = y + 1;
        }

        emptyTrack = count == 0 && blank >= (bottom - top) * 0.95;
        if (count >= minLength && end - first - count <= Math.Max(Px(2), tolerance) && end - first < bottom - top)
        {
            var thumb = new PixelRect(x - Px(2), first, Px(4), end - first);
            hits[key + "Thumb"] = thumb;
            if (first <= top + tolerance) hits[key + "Top"] = thumb;
            if (end >= bottom - tolerance) hits[key + "Bottom"] = thumb;
            return true;
        }
        return false;
    }
}
