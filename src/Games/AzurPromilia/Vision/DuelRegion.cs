using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record DuelOpponent(string Id, Pixel Point, bool Defeated, bool Selected, string? Name = null);
public sealed record DuelDestination(string Id, Pixel Point);

public sealed record DuelRegion
{
    public string Area { get; init; } = "";
    public int Tier { get; init; }
    public DuelOpponent[] Opponents { get; init; } = [];
    public DuelDestination[] Areas { get; init; } = [];
    public DuelDestination[] Tiers { get; init; } = [];
    public bool AreaPicker { get; init; }
    public bool LevelUp { get; init; }
    public Pixel? Enter { get; init; }
    public Pixel? SwitchArea { get; init; }
    public Pixel? Teleport { get; init; }
    public Pixel? Reward { get; init; }
    public Pixel? Claim { get; init; }
    public Pixel? Dismiss { get; init; }

    public static async ValueTask<DuelRegion?> ReadAsync(Frame frame, IReadOnlyList<TextHit> words,
        Func<string, string, bool> matches, Func<PixelRect, CancellationToken, ValueTask<IReadOnlyList<TextHit>>> read,
        CancellationToken token)
    {
        // The title is centered, the star tabs and the drawers stay on their respective edges.
        PixelRect Box(int x, int y, int w, int h, string anchor = "left") =>
            new Area(anchor, x * 1.5, y * 1.5, w * 1.5, h * 1.5).Bounds(frame.Content);
        Pixel? Find(string key, PixelRect box, IReadOnlyList<TextHit>? candidates = null) =>
            (candidates ?? words).FirstOrDefault(word => box.Contains(word.Bounds.Center) &&
                matches(key, word.Text))?.Bounds.Center;
        async ValueTask<Pixel?> Retry(string key, PixelRect box) => Find(key, box) ??
            Find(key, box, await read(box, token).ConfigureAwait(false));

        var levelUp = Box(585, 290, 215, 70, "center");
        var close = Box(480, 575, 242, 72, "center");
        // The blue double arrow and the pale banner isolate this dialog before retrying OCR.
        bool arrow = Fraction(frame, Box(874, 410, 29, 29, "center"),
            static (r, g, b) => b - r > 18 && b - g > 7 && r > 95) > .18;
        bool banner = arrow && Fraction(frame, Box(550, 375, 70, 70, "center"), Light) > .8;
        if ((Find("duelLevelUp", levelUp) != null || banner &&
            Find("duelLevelUp", levelUp, await read(levelUp, token).ConfigureAwait(false)) != null) &&
            await Retry("duelClose", close).ConfigureAwait(false) is { } closePoint)
            return new() { LevelUp = true, Dismiss = closePoint };

        var title = Box(25, 8, 300, 60);
        var tab = Find("duelRegionTab", Box(646, 64, 310, 66, "right"));
        if (Find("duelCenter", title) != null || tab != null)
        {
            bool trainer = Find("duelTrainer", Box(964, 513, 260, 112, "right")) != null;
            bool active = Fraction(frame, Box(692, 84, 56, 20, "right"), Light) > .6;
            if (trainer || tab != null && active)
                return new() { Enter = Box(730, 245, 410, 220, "right").Center };
            return tab == null ? null : new() { Enter = tab };
        }

        var header = Box(487, 8, 306, 74, "center");
        string ReadAreaName(IReadOnlyList<TextHit> candidates)
        {
            for (int index = 1; index <= 3; index++)
                if (Find($"duelArea{index}", header, candidates) != null) return index.ToString();
            return "";
        }
        string area = ReadAreaName(words);

        if (Find("duelDeselect", Box(300, 90, 310, 340)) is { } guide)
        {
            var selected = Box(118, 110, 158, 302);
            return new() { Area = area, Dismiss = new Pixel(selected.Center.X, guide.Y) };
        }
        List<DuelDestination> tiers = [];
        int tier = 0;
        // An unlocked tab has a solid white star. The padlock is hollow in the middle.
        for (int index = 1; index <= 6; index++)
        {
            int y = 139 + (int)Math.Round((index - 1) * 66.7);
            var star = Box(43, y - 11, 23, 23);
            if (Fraction(frame, star, Light) < .25) continue;
            if (Fraction(frame, star, static (r, g, b) => r > 215 && r - g > 25 && r - b > 76) > .14)
                tier = index;
            else tiers.Add(new(index.ToString(), star.Center));
        }
        if (tier == 0) return null;
        if (area.Length == 0)
            area = ReadAreaName(await read(header, token).ConfigureAwait(false));
        if (area.Length == 0 && Find("duelTitle", title) == null) return null;
        DuelRegion region = new() { Area = area, Tier = tier };

        var level = Box(945, 35, 170, 68, "right");
        if (Find("duelRegionLevel", Box(780, 20, 462, 380, "right")) != null ||
            Fraction(frame, Box(810, 95, 32, 46, "right"), Paper) > .83 &&
            await Retry("duelRegionLevel", level).ConfigureAwait(false) != null)
        {
            bool enabled = Fraction(frame, Box(877, 651, 92, 28, "right"),
                static (r, g, b) => r > 225 && g > 170 && r - b > 68) > .7;
            return region with
            {
                Claim = enabled ? await Retry("duelRegionClaim", Box(837, 625, 376, 80, "right")).ConfigureAwait(false) : null,
                Dismiss = Box(320, 425, 98, 60).Center
            };
        }

        // With the area drawer open, each crest has its name underneath. Its place
        // in this list is stable even when the small font is lost in full-frame OCR.
        if (Fraction(frame, Box(1086, 494, 16, 82, "right"), Paper) > .83 &&
            Fraction(frame, Box(1110, 646, 48, 38, "right"), Paper) > .83)
        {
            List<DuelDestination> areas = [];
            for (int index = 1; index <= 3; index++)
            {
                int y = 147 + (index - 1) * 157;
                var label = Box(1116, y - 16, 122, 32, "right");
                if (index.ToString() != area && Fraction(frame, label, static (r, g, b) => r < 105 && g < 105 && b < 105) > .2)
                    areas.Add(new(index.ToString(), label.Center));
            }
            return region with { AreaPicker = true, Areas = areas.ToArray(), Dismiss = Box(320, 425, 98, 60).Center };
        }

        static string? Name(IReadOnlyList<TextHit> candidates, PixelRect box) => InteractionRows.Lines(candidates, box)
            .FirstOrDefault(line => line.Text.Length >= 2 && line.Text.All(char.IsLetter))?.Text;

        List<DuelOpponent> opponents = [];
        for (int row = 1; row <= 5; row++)
        {
            int y = 139 + (int)Math.Round((row - 1) * 60.6);
            var card = Box(190, y - 23, 83, 45);
            if (Fraction(frame, card, Paper) < .55) continue;
            bool selected = Fraction(frame, card, Light) > .5;
            bool defeated = Fraction(frame, Box(251, y - 21, 21, 21),
                static (r, g, b) => g - r > 15 && g - b > 18 && g < 165) > .06;
            // Windows OCR can place a neighboring name in a list row. Use the detail for travel.
            string? name;
            if (selected)
            {
                var detail = Box(962, 70, 168, 52, "right");
                name = Name(words, detail) ?? Name(await read(detail, token).ConfigureAwait(false), detail);
            }
            else name = Name(words, Box(185, y, 93, 23));
            opponents.Add(new($"{area}/{tier}/{row}", card.Center, defeated, selected, name));
        }
        if (opponents.Count == 0) return null;
        region = region with { Opponents = opponents.ToArray() };
        if (opponents.Any(o => o.Selected))
            return region with { Teleport = await Retry("duelTeleport", Box(885, 610, 378, 87, "right")).ConfigureAwait(false) };

        bool reward = Fraction(frame, Box(1221, 90, 18, 18, "right"),
            static (r, g, b) => r > 190 && r - g > 60 && r - b > 60) > .12;
        return region with
        {
            Tiers = tiers.ToArray(),
            SwitchArea = Box(1160, 607, 94, 80, "right").Center,
            Reward = reward ? Box(1148, 107, 84, 84, "right").Center : null
        };
    }

    private static bool Light(int r, int g, int b) => r > 220 && g > 218 && b > 210;
    private static bool Paper(int r, int g, int b) => r > 171 && g > 163 && r - b is > 7 and < 44 && r - g < 25;

    private static double Fraction(Frame frame, PixelRect box, Func<int, int, int, bool> matches)
    {
        int count = 0;
        for (int y = box.Y; y < box.Bottom; y++)
        for (int x = box.X; x < box.Right; x++)
        {
            int i = y * frame.Stride + x * 4;
            if (matches(frame.Pixels[i + 2], frame.Pixels[i + 1], frame.Pixels[i])) count++;
        }
        return count / (double)Math.Max(1, box.Width * box.Height);
    }
}
