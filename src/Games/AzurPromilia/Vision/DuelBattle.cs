using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record DuelBattle(int Active, int Energy, Pixel? Card, Pixel Target, int WeakSlot, Pixel? ReplaceAt, bool Placing,
    bool ShouldReplace = false)
{
    // The score and hand are centered. The pause button stays at the right edge.
    private readonly struct Hud(Frame frame)
    {
        private readonly double scale = frame.Content.Height / 720d;
        public Pixel Point(double x, double y) => new(frame.Content.Center.X + (int)Math.Round((x - 640) * scale),
            frame.Content.Y + (int)Math.Round(y * scale));

        public (double X, double Y) Position(TextHit hit) =>
            (640 + (hit.Bounds.Center.X - frame.Content.Center.X) / scale, (hit.Bounds.Center.Y - frame.Content.Y) / scale);

        public PixelRect Region(double x, double y, double width, double height)
        {
            var start = Point(x, y);
            var end = Point(x + width, y + height);
            return new PixelRect(start.X, start.Y, end.X - start.X, end.Y - start.Y).Intersect(frame.Content);
        }

        public (int R, int G, int B) Color(double x, double y)
        {
            var point = Point(x, y);
            if (!frame.Content.Contains(point)) return default;
            int index = point.Y * frame.Stride + point.X * 4;
            return (frame.Pixels[index + 2], frame.Pixels[index + 1], frame.Pixels[index]);
        }

        public bool Visible()
        {
            // Both bars drain from the outside towards the timer. The pause glyph stays
            // visible when a deployment modal dims the rest of the scene.
            int colors = 0;
            for (int x = 538; x <= 552; x += 7)
            {
                var ally = Color(x, 43);
                var enemy = Color(1280 - x, 43);
                if (ally.B - ally.R > 60 && enemy.R - enemy.B > 42) colors++;
            }
            if (colors == 0) return false;
            double pause = 640 + (frame.Content.Right - frame.Content.Center.X) / scale - 31;
            int strokes = 0;
            for (int y = 30; y <= 42; y += 2)
            {
                int gap = Color(pause, y).G;
                if (Color(pause - 5, y).G > gap + 45 && Color(pause + 5, y).G > gap + 45) strokes++;
            }
            return strokes >= 4;
        }
    }

    public static bool Visible(Frame frame) => frame.Content.Height > 0 && new Hud(frame).Visible();

    internal static DuelBattle? Read(Frame frame, IReadOnlyList<TextHit> words, Func<string, string, bool> matches,
        LineReader? reader, CancellationToken token)
    {
        if (!Visible(frame)) return null;
        var hud = new Hud(frame);
        bool replace = words.Any(w => matches("duelReplace", w.Text));
        bool placing = words.Any(w => matches("duelPlacing", w.Text));
        // The three portrait rings also work under the dimmed tutorial overlay.
        int portraits = 0, replacement = 0, lowest = int.MaxValue;
        for (int slot = 1; slot <= 3; slot++)
        {
            int health = Ring(hud, slot);
            if (health >= 12) portraits++;
            if (health > 0 && health < lowest) (replacement, lowest) = (slot, health);
        }
        if (replace || portraits >= 2)
        {
            Pixel? point = replacement == 0 ? null : hud.Point(PortraitX(replacement), 561);
            return new(3, 0, null, default, replacement, point, false);
        }

        int active = 0, weakSlot = 0, minimum = int.MaxValue;
        for (int slot = 1; slot <= 3; slot++)
        {
            int health = Health(hud, slot);
            if (health < 0) break;
            active++;
            if (health < minimum) (weakSlot, minimum) = (slot, health);
        }

        int energy = 0;
        while (energy < 3 && Charged(hud, energy)) energy++;
        bool weak = active == 3 && minimum <= 13; // A quarter of the 52 px strip.
        using var image = reader == null ? null : frame.View();
        // A nearly full pip can already look lit. The printed count updates at completion.
        if (energy > 0 && image != null)
        {
            var line = reader!.Read(image, hud.Region(735, 390, 20, 27), token, singleLine: true);
            if (line is [var count] && int.TryParse(count.Text, out int pips) && pips is >= 0 and <= 3)
                energy = pips;
        }
        if (placing || energy == 0 || active == 3 && !weak)
            return new(active, energy, null, default, weakSlot, null, placing);

        var choice = Hand(hud, words, matches, image, reader, token);
        var target = choice.Ranged ? hud.Point(453, 456) : hud.Point(549, 382);
        return new(active, energy, choice.Card, target, weakSlot, null, false, weak && choice.Card != null);
    }

    // A partly filled strip still has a neutral gray track to its right. The
    // reserve diamonds can be blue too, but never span a whole strip.
    private static int Health(Hud hud, int slot)
    {
        int best = -1;
        for (int y = 75; y <= 76; y++)
        {
            int filled = 0, empty = 0;
            for (int x = 223; x < 275; x++)
            {
                var (r, g, b) = hud.Color(x + 66 * (slot - 1), y);
                if (b > 160 && b - r > 52 && b - g > 20 && g > 105) filled++;
                else if (g is >= 65 and <= 110 && Math.Abs(r - g) < 20 && Math.Abs(b - g) < 20) empty++;
            }
            if (filled + empty >= 45) best = Math.Max(best, filled);
        }
        return best;
    }

    private static bool Charged(Hud hud, int index)
    {
        // Each pip fades in from the bottom. Read only the top of the emblem.
        int light = 0;
        for (int x = 774; x <= 782; x++)
        for (int y = 396; y <= 400; y++)
        {
            var (r, g, b) = hud.Color(x + 26 * index, y);
            if (Math.Min(r, Math.Min(g, b)) > 166 && Math.Abs(r - g) < 34 && Math.Abs(g - b) < 34) light++;
        }
        return light >= 27;
    }

    private static int PortraitX(int slot) => 498 + 148 * (slot - 1);

    private static int Ring(Hud hud, int slot)
    {
        int arcs = 0;
        for (int i = 0; i < 36; i++)
        {
            double angle = i * Math.PI / 18;
            var (r, g, b) = hud.Color(PortraitX(slot) + 59 * Math.Sin(angle), 561 - 59 * Math.Cos(angle));
            if (b > 50 && b > 1.5 * r && b > 1.16 * g && g > 1.3 * r) arcs++;
        }
        return arcs;
    }

    // Keep the trailing numeric group when OCR joins the card label and level.
    internal static int CardLevel(string text)
    {
        int end = text.Length;
        while (end > 0 && !char.IsAsciiDigit(text[end - 1])) end--;
        int start = end;
        while (start > 0 && char.IsAsciiDigit(text[start - 1])) start--;
        return int.TryParse(text.AsSpan(start, end - start), out int level) && level is >= 1 and <= 100 ? level : 0;
    }

    internal static (bool Selected, Pixel? Card) FirstPick(Frame frame, IReadOnlyList<TextHit> words, Func<string, string, bool> matches,
        LineReader? reader, CancellationToken token)
    {
        var hud = new Hud(frame);
        using var image = reader == null ? null : frame.View();
        int best = 0;
        int bestIndex = -1, selected = -1;
        for (int i = 0; i < 8; i++)
        {
            double center = 266 + 106.5 * i;
            int level = 0, role = 0;
            foreach (var word in words)
            {
                var (x, y) = hud.Position(word);
                if (Math.Abs(x - center) > 45) continue;
                if (y is >= 606 and <= 618) level = Math.Max(level, FirstLevel(word));
                if (y is >= 592 and <= 605)
                {
                    int rank = matches("duelMelee", word.Text) ? 3 : matches("duelTank", word.Text) ? 2 :
                        matches("duelRanged", word.Text) ? 1 : 0;
                    role = Math.Max(role, rank);
                }
            }
            if (level == 0 && image != null)
            {
                var label = hud.Region(center - 15, 606, 30, 12);
                level = ReadFirstLevel(label);
                if (level == 0) level = ReadFirstLevel(hud.Region(center - 17, 604, 29, 14));
            }
            if (level == 0) return default;

            // Require a single bright, downward selection marker above the cards.
            int marker = hud.Color(center, 464).G;
            if (marker > hud.Color(center, 455).G + 24 && marker > hud.Color(center, 470).G + 20)
            {
                if (selected >= 0) return default;
                selected = i;
            }
            int score = level * 4 + role;
            if (score > best) (best, bestIndex) = (score, i);
        }
        if (selected < 0) return default;
        return selected == bestIndex ? (true, null) : (false, hud.Point(266 + 106.5 * bestIndex, 550));

        int ReadFirstLevel(PixelRect area) => area.Width > 0 && area.Height > 0 &&
            reader!.Read(image!, area, token, singleLine: true) is [var line] ? FirstLevel(line) : 0;
    }

    private static int FirstLevel(TextHit line)
    {
        if (line.Score < .8) return 0;
        var text = TextMatch.Compact(line.Text);
        return text.StartsWith("Lv", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(text.AsSpan(2).TrimStart('.'), out int level) && level is >= 1 and <= 100 ? level : 0;
    }

    private static int ReadLevel(Mat image, PixelRect area, LineReader reader, CancellationToken token)
    {
        if (area.Width == 0 || area.Height == 0) return 0;
        var line = reader.Read(image, area, token, singleLine: true);
        return line is [var word] ? CardLevel(word.Text) : 0;
    }

    private static (Pixel? Card, bool Ranged) Hand(Hud hud, IReadOnlyList<TextHit> words, Func<string, string, bool> matches,
        Mat? image, LineReader? reader, CancellationToken token)
    {
        int best = 0;
        (Pixel? Card, bool Ranged) choice = default;
        // Each card that leaves the fan shifts the others by half a card.
        // Use the red droplet at the top left of each card as its own anchor.
        for (int offset = -6; offset <= 6; offset++)
        {
            double markerX = 591 + 55 * offset;
            double markerY = 535 + 1.37 * offset * offset - 2.4 * offset;
            int red = 0;
            for (int dx = -9; dx <= 9; dx += 2)
            for (int dy = -9; dy <= 9; dy += 2)
            {
                var (r, g, b) = hud.Color(markerX + dx, markerY + dy);
                if (r > 195 && r - g > 60 && r - b > 60) red++;
            }
            if (red < 38) continue;

            double levelX = 638.5 + 48.4 * offset, levelY = 671.2 + 1.17 * offset * offset - .32 * offset;
            int level = 0;
            bool recommended = false, ranged = false;
            foreach (var word in words)
            {
                var (x, y) = hud.Position(word);
                if (Math.Abs(y - levelY) < 11 && Math.Abs(x - levelX) < 38)
                    level = Math.Max(level, CardLevel(word.Text));
                if (Math.Abs(x - levelX) < 48 && y > levelY - 32 && y < levelY)
                    ranged |= matches("duelRanged", word.Text) || matches("duelSupport", word.Text);
                if (Math.Abs(x - 640 - 57 * offset) < 42 && y > markerY - 75 && y < markerY)
                    recommended |= matches("duelRecommend", word.Text);
            }
            if (image != null && level == 0)
            {
                // Outer cards rotate with the fan. Rectify just the level line,
                // preserving native resolution before passing it to the recognizer.
                var center = hud.Point(levelX, levelY);
                double scale = image.Height / 720d;
                int width = (int)Math.Round(30 * scale), height = (int)Math.Round(12 * scale);
                using var rotation = Cv2.GetRotationMatrix2D(new(center.X, center.Y), offset * 2.75, 1);
                rotation.Set(0, 2, rotation.At<double>(0, 2) + width / 2 - center.X);
                rotation.Set(1, 2, rotation.At<double>(1, 2) + height / 2 - center.Y);
                using var label = new Mat();
                Cv2.WarpAffine(image, label, rotation, new(width, height), InterpolationFlags.Linear);
                level = ReadLevel(label, new(0, 0, width, height), reader!, token);
            }
            int score = level * 2 + (recommended ? 1 : 0);
            if (score <= best) continue;
            best = score;
            choice = (hud.Point(640 + 52 * offset, levelY - 71), ranged || BackRowIcon(hud, levelX, levelY, offset));
        }
        return choice;
    }

    private static bool BackRowIcon(Hud hud, double x, double y, int offset)
    {
        // The role badge survives even when the small, rotated label is unreadable.
        // Bow = orange, healer = green, support = purple.
        double angle = offset * 2.75 * Math.PI / 180;
        int hits = 0;
        for (int dx = -32; dx <= -26; dx++)
        for (int dy = -16; dy <= -11; dy++)
        {
            var (r, g, b) = hud.Color(x + dx * Math.Cos(angle) - dy * Math.Sin(angle),
                y + dx * Math.Sin(angle) + dy * Math.Cos(angle));
            if (r > 124 && r - g > 32 && g - b > 17 || g > 96 && g - r > 25 && g - b > 25 ||
                b > 100 && b - g > 16 && r - g > 5) hits++;
        }
        return hits >= 5;
    }
}
