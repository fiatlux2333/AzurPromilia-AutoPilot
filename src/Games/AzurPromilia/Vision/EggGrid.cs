using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed partial class ScreenAnalysis
{
    private const double EggPitch = 148.5;

    private void ReadEggRows(PixelRect grid, int bottom)
    {
        int Column(int col) => grid.X + Px(64 + 127 * col);

        // Align on the strongest row of nests, then allow for motion at the fading edges.
        int Peak(int from, int to)
        {
            int best = 0, center = 0;
            for (int y = from; y <= to; y++)
            {
                int score = 0;
                for (int col = 0; col < 5; col++)
                    score += Math.Max(0, NestContrast(Column(col), y));
                if (score <= best) continue;
                best = score;
                center = y;
            }
            return center;
        }

        int top = grid.Y + Px(35), last = bottom - Px(56);
        int anchor = Peak(top, last);
        if (anchor == 0) return;
        int rows = 0, lastOffset = 0, nextCell = 0;
        for (int offset = -4; offset <= 4 && rows < 5; offset++)
        {
            int predicted = anchor + Px(offset * EggPitch);
            if (predicted < top || predicted > last) continue;
            int y = Peak(predicted - Px(25), predicted + Px(25));
            if (y < top || y > last) continue;
            // Require a distinct rim in the row before accepting its fainter neighbours.
            int strongest = 0;
            for (int col = 0; col < 5; col++)
                strongest = Math.Max(strongest, NestContrast(Column(col), y));
            if (strongest < 185) continue;
            if (rows > 0 && offset != lastOffset + 1) hits["eggGap"] = grid;
            lastOffset = offset;
            for (int col = 0; col < 5; col++)
            {
                int x = Column(col);
                if (NestContrast(x, y) < 150) continue;
                int cell = rows * 5 + col;
                if (cell != nextCell) hits["eggGap"] = grid;
                nextCell = cell + 1;
                ReadEggBadge(cell, x, y);
            }
            if (rows == 0) hits["eggRow0"] = PointAt(grid.Center.X, y);
            rows++;
        }
        if (rows > 0) hits["eggRows." + rows] = grid;
    }

    // The nest has dark rims on both sides, even for pale eggs and eggs with a corner icon.
    private int NestContrast(int x, int y)
    {
        int Edge(int column) => ColorAt(column, y).G - ColorAt(column, y + Px(13)).G
            + ColorAt(column, y + Px(53)).G - ColorAt(column, y + Px(40)).G;
        return Edge(x - Px(39)) + Edge(x - Px(33)) + Edge(x + Px(33)) + Edge(x + Px(39));
    }

    private void ReadEggBadge(int i, int x, int y)
    {
        int active = 0, waiting = 0, left = 0, halo = 0;
        for (int dx = -32; dx <= 32; dx += 2)
        for (int dy = 26; dy <= 40; dy += 2)
        {
            var (r, g, b) = ColorAt(x + Px(dx), y + Px(dy));
            if (g > r + 12 && g > b + 30 && g > 140) active++;
            if (r > 215 && g is > 138 and < 205 && b < 120)
            {
                waiting++;
                // The cursor can cover the label while leaving its solid left end visible.
                if (dx <= -26) left++;
            }
        }
        for (int dx = -14; dx <= 14; dx++)
        for (int dy = -43; dy <= -33; dy++)
        {
            var (r, g, b) = ColorAt(x + Px(dx), y + Px(dy));
            if (r > 235 && g > 208 && b < 205 && r - b > 36) halo++;
        }
        var point = PointAt(x, y);
        if (active >= 100) hits["activeEgg" + i] = point;
        else if (waiting >= 85 || left >= 28) hits["waitingEgg" + i] = point;
        else hits["egg" + i] = point;
        if (halo >= 30) hits["selectedEgg" + i] = point;
    }
}
