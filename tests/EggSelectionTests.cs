using Apap.Plugins.Home;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckEggSelection()
    {
        Check(EggSelection.Choose(false, true, true, true, false, false) == EggSelection.Decision.Skip, "protection overrides start");
        Check(EggSelection.Choose(false, false, false, false, true, false) == EggSelection.Decision.Retry, "retry missed egg selection");
        Check(EggSelection.Choose(false, false, false, false, false, true) == EggSelection.Decision.Skip, "failed selection advances");
        Check(EggSelection.Choose(false, true, false, false, false, true) == EggSelection.Decision.Skip, "unknown details never start incubation");
        Check(EggSelection.Choose(false, true, false, true, false, false) == EggSelection.Decision.Start, "confirmed ordinary egg");
        Check(EggSelection.Choose(true, true, false, true, false, false) == EggSelection.Decision.Skip, "queued egg cannot start again");
        var first = new EggPage(new(0, 0, 4, 30), 0, 5, false);
        var middle = new EggPage(new(0, 9, 4, 30), 74, 4, false);
        var end = new EggPage(new(0, 12, 4, 30), 0, 5, true);
        Check(middle.Overlap(first, 740) == 3, "partial leading row after scrolling");
        Check(end.Overlap(middle, 740) == 4, "bottom reveals only a trailing row");
        Check(EggSelection.ResumeCell(middle, middle, 13, 740) == 13, "stay on the next cell after moving a submitted egg to the front");
        Check(EggSelection.ResumeCell(middle, first, 13, 740) == 23, "recover the next cell when another nest opens at the top");
        Check(EggSelection.ResumeCell(first, middle, 24, 740) == 14, "restore the column across overlapping pages");
        Check(EggSelection.ResumeCell(end, first, 20, 740) >= 25, "scroll past checked rows without reopening details");
        Check(EggSelection.ResumeCell(first, end, 1, 740) < 0, "overshooting the cursor requires repositioning");
        var alarm = new HomeAlarm();
        var now = DateTimeOffset.UtcNow;
        var reading = HomeSchedule.Plan(22, [120], 1, now);
        var cached = new HomeIndex(Scanned: now, Nests: [reading, reading with { Number = 10 }, reading with { Number = 30 }]);
        var updated = HomeSchedule.RecordNest(cached, reading with { Scroll = 6 });
        Check(updated.Scanned == now && updated.Nests is { Length: 3 } && updated.Nests.Single(p => p.Number == 22).Scroll == 6,
            "one measured nest replaces only its own plan");
        var moved = HomeSchedule.RecordNest(cached, reading with { Number = 31 });
        Check(moved.Scanned == default && moved.Nests is { Length: 3 } && moved.Nests.Any(p => p.Number == 31),
            "changed nest numbers require a new survey without overflowing the saved index");
        var nests = new Dictionary<int, (int Free, int Scroll)> { [10] = (3, 2), [22] = (0, 5), [26] = (1, 8) };
        Check(EggSelection.PassTargets(nests, true, 26) is [26, 10], "fill open nest first and omit full nests");
        Check(EggSelection.PassTargets(nests, false, 10) is [10, 22, 26], "final collection covers every nest even after reaching list end");
        var empty = HomeSchedule.Plan(22, [], 5, now, lead: 0);
        Check(HomeSchedule.NestAlarm(empty, true) == now.AddMinutes(10) && HomeSchedule.NestAlarm(empty, false) == default,
            "revisit an emptied nest after final collection without repeatedly visiting empty stock");
        var job = new Job("home", Home: new(["hatch"], false, true, [], [], [], []));
        alarm.Schedule(0, new("hatch", 10, now, job, false));
        alarm.Schedule(0, new("hatch", 22, now.AddMinutes(2), job, false));
        alarm.Schedule(0, new("hatch", 26, now.AddMinutes(8), job, false));
        Check(alarm.DueGroup(now.AddMinutes(2), 0) is [{ Building: 10, VisitNests: [10, 22] }] && alarm.Visits.Length == 3,
            "only due nests share one scan and retain their individual alarms until measured");
    }
}
