using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.Home;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CommunityVisitChecks(DateTimeOffset now)
    {
        var first = new CommunityBinding("local", "nest", "1.0.0", new string('a', 64), "hatch", new string('b', 32));
        var second = first with { Grant = new string('c', 32) };
        var options = new HomeOptions(["hatch"], false, false, [], [], [], [], ["hatch"]);
        var native = new Job("home", Home: options);
        var a = native with { Community = first };
        var b = native with { Community = second };
        var alarm = new HomeAlarm();
        long run = alarm.NewRun();
        foreach (var job in new[] { a, native, b })
            alarm.Schedule(run, new("hatch", 1, now, job, false));
        alarm.Schedule(run, new("hatch", 2, now, a, false));
        alarm.Schedule(run, new("hatch", 3, now, native, false));
        alarm.Schedule(run, new("hatch", 4, now, b, false));
        Check(alarm.DueGroup(now, run) is
            [{ Community: var x, VisitNests: [1, 2] }, { Community: null, VisitNests: [1, 3] },
             { Community: var y, VisitNests: [1, 4] }] && x == first && y == second,
            "only merge nests within one grant, including overlapping native buildings");

        var saved = JsonSerializer.SerializeToUtf8Bytes(alarm.Visits, JsonFile.Options);
        var stored = JsonSerializer.Deserialize<HomeVisit[]>(saved, JsonFile.Options)!;
        var off = options with { RepeatModules = [] };
        alarm.Schedule(run, new("hatch", 1, default, a, false));
        Check(alarm.Visits.Count(v => v.Number == 1) == 2, "empty nest clears only its reporting grant");
        alarm.ApplyOptions(run, off, second);
        Check(alarm.Visits.Length == 3 && alarm.Visits.All(v => v.Job.Community != second),
            "community options leave native and sibling grants intact");
        alarm.ApplyOptions(run, off);
        Check(alarm.Visits is [{ Number: 2, Job.Community: var owner }] && owner == first,
            "native options leave community visits intact");

        bool Allowed(Job j) => j.Community == second;
        alarm.Restore(stored);
        long next = alarm.NewRun();
        var snapshot = alarm.Visits;
        int checks = 0;
        var kept = HomeAlarm.ApprovedVisits(snapshot, job => { checks++; return Allowed(job); });
        Check(checks == 2, "check each grant once without looking up native jobs");
        Check(alarm.TryPrune(next, snapshot, kept) && kept.Length == 4, "revocation preserves native and approved visits");
        alarm.Schedule(run, new("hatch", 1, now, a, false));
        alarm.ApplyOptions(run, off, second);
        Check(alarm.Visits == kept && alarm.DueGroup(now, run).Length == 0, "old worker cannot restore a revoked visit");
        alarm.Schedule(next, new("hatch", 1, now.AddHours(1), b, false));
        Check(!alarm.TryPrune(next, kept, kept) && alarm.Visits[^1].At == now.AddHours(1),
            "stale approval results cannot overwrite a rearmed timer");
        snapshot = alarm.Visits;
        alarm.Cancel();
        Check(!alarm.TryPrune(next, snapshot, snapshot) && alarm.Due == null, "stop wins over approval checks");
        alarm.Restore(HomeAlarm.ApprovedVisits(stored, Allowed));
        Check(alarm.DueGroup(now, alarm.Generation) is
            [{ Community: null, VisitNests: [1, 3] }, { Community: var restored, VisitNests: [1, 4] }] && restored == second,
            "restoring an older index cannot revive a revoked grant");

        var mill = native with { Home = options with { Modules = ["mill"], RepeatModules = ["mill"] } };
        var production = first with { Plan = "mill", Grant = new string('d', 32) };
        alarm.Cancel();
        long millRun = alarm.NewRun();
        alarm.Schedule(millRun, new("mill", 7, now, mill, false));
        alarm.Schedule(millRun, new("mill", 7, now, mill with { Community = production, Quantity = 12 }, false));
        Check(alarm.DueGroup(now, millRun) is [{ Community: null, Quantity: 1 },
            { Community: var grant, Quantity: 12, VisitNests: null }] && grant == production,
            "native and granted mill orders keep separate quantities on the same building");
        Check(alarm.Defer(millRun, alarm.Pending("mill", production), now) &&
            alarm.DueGroup(now, millRun) is [{ Community: null, Building: 7 }] &&
            alarm.Pending("mill", production) is [{ Retry: true }],
            "deferring a granted order cannot delay a native visit to the same building");
    }

    private static void ProductionEvidenceChecks()
    {
        var proof = new ProductionEvidence();
        proof.Begin(10, 1, 2);
        Check(!proof.Confirm(10, 12) && !proof.Confirm(11, 12) && !proof.Confirm(11, 12) && proof.Confirm(12, 12),
            "MAX needs two distinct later readings of the same longer duration");
        Check(!proof.Confirm(13, 12) && !proof.Confirm(14, 12), "duration evidence is consumed once");
        proof.Begin(20, 1, 2);
        Check(!proof.Confirm(21, 2) && !proof.Confirm(22, 2) && !proof.Confirm(23, 1) && !proof.Confirm(24, 1),
            "unchanged MAX or shorter duration cannot replace quantity");
        Check(!proof.Confirm(25, 12) && !proof.Confirm(26, 0) && !proof.Confirm(27, 12) && !proof.Confirm(28, 16),
            "missing or changing duration interrupts confirmation");
        Check(!proof.Confirm(29, 0) && !proof.Confirm(30, 12) && proof.Confirm(31, 12),
            "after a missing timer two new matching observations may confirm the original MAX");
        proof.Begin(32, 1, 2);
        proof.Confirm(33, 16);
        proof.Reset();
        Check(!proof.Confirm(34, 16) && !proof.Confirm(35, 16), "reset drops the old selection and duration");
        proof.Begin(31, 0, 2);
        Check(!proof.Confirm(32, 12) && !proof.Confirm(33, 12), "missing initial amount cannot arm MAX");
        proof.Begin(34, 1, 0);
        Check(!proof.Confirm(35, 12) && !proof.Confirm(36, 12), "missing initial duration cannot arm MAX");
        proof.Begin(40, 1, 2);
        Check(!proof.Confirm(41, 12) && !proof.Confirm(39, 12) && !proof.Confirm(42, 12), "frame rollback invalidates MAX");
    }

    private static void HomeQueueChecks(DateTimeOffset now, Job job)
    {
        ProductionEvidenceChecks();
        CommunityVisitChecks(now);
        Check(!SmeltPlan.Selected(["recipe17", "metal16", "produce"], 17, true) &&
            !SmeltPlan.Selected(["selectedRecipe17"], 17, true) && !SmeltPlan.Selected(["metal16", "metal17"], 17, true) &&
            SmeltPlan.Selected(["recipe17", "metal17"], 17, true), "studio needs the requested product in the detail panel");
        Check(SmeltPlan.Selected(["selectedRecipe2"], 2, false) && !SmeltPlan.Selected(["selectedRecipe2", "metal1"], 2, false),
            "furnace selection remains valid only without conflicting product evidence");
        var alarm = new HomeAlarm();
        foreach (int minute in new[] { 0, 6, 11, 17 })
            alarm.Schedule(0, new("craft", minute + 1, now.AddMinutes(minute), job, false));
        Check(alarm.DueGroup(now.AddMinutes(7), 0) is [{ Building: 1 }] &&
            alarm.DueGroup(now.AddMinutes(10), 0) is [{ Building: 1 }], "wait for the entire next group");
        long generation = alarm.NewRun();
        Check(alarm.DueGroup(now.AddMinutes(18), 0).Length == 0 &&
            alarm.DueGroup(now.AddMinutes(18), generation) is [{ Building: 7 }, { Building: 12 }] &&
            alarm.DueGroup(now.AddMinutes(18), generation) is [{ Building: 18 }], "only a current dispatch advances rotation");
        alarm.Schedule(generation, new("craft", 18, now.AddMinutes(24), job, false));
        Check(alarm.DueGroup(now.AddMinutes(25), generation) is [{ Building: 1 }],
            "a freshly rearmed group cannot keep the oldest group waiting");
        alarm.Restore(alarm.Visits);
        Check(alarm.DueGroup(now.AddMinutes(18), generation) is [{ Building: 1 }], "restored plans start at earliest due group");

        var retry = new HomeAlarm();
        retry.Schedule(0, new("craft", 13, now.AddHours(-2), job, false));
        retry.Schedule(0, new("craft", 9, now.AddMinutes(-10), job, false));
        var original = retry.Visits;
        Check(!retry.Defer(1, original, now) && retry.Defer(0, [original[0]], now) &&
            retry.DueGroup(now, 0) is [{ Building: 9 }], "only the failed visit backs off; stale runs cannot defer alarms");
        retry.Schedule(0, new("craft", 9, now.AddMinutes(2), job, false));
        Check(!retry.Defer(0, original, now) && retry.Due == now.AddMinutes(2) &&
            retry.DueGroup(now.AddMinutes(2), 0) is [{ Building: 9 }], "retry cannot delay another queue or replace new readings");
        retry.Schedule(0, new("craft", 9, default, job, false));
        retry.Restore(retry.Visits);
        Check(retry.DueGroup(now.AddSeconds(16), 0).Length == 0 && retry.DueGroup(now.AddMinutes(5), 0) is [{ Building: 13 }],
            "a restored retry waits five minutes instead of waking at the next probe");
        retry.Cancel();
        Check(!retry.Defer(0, original, now) && retry.Due == null, "late failures cannot revive cancelled visits");

        for (int bits = 0; bits < 16; bits++)
        {
            int free = MillView.FreeSlots((bits & 8) != 0, (bits & 4) != 0, (bits & 2) != 0, (bits & 1) != 0);
            Check(free == Array.IndexOf(new[] { 0, 1, 3, 7, 15 }, bits), "idle slots must form a suffix");
        }

        var queue = new QueueTime();
        queue.Observe(2, 0, now);
        Check(queue.Estimated && queue.End == now.AddSeconds(300), "missing initial clock uses the five minute fallback");
        queue.Collected();
        queue.Observe(3, 180, now);
        Check(!queue.Estimated && queue.End == now.AddSeconds(180), "single remaining clock replaces the initial estimate");
        queue.Collected();
        Check(queue.NeedsReading, "confirmed collection reopens the timer reading");
        queue.Observe(4, 0, now.AddMinutes(1));
        Check(queue.End == default && !queue.Estimated, "collecting the last batch clears the old finish time");
        queue.Add(30, now.AddMinutes(1));
        Check(queue.End == now.AddSeconds(90) && !queue.NeedsReading, "refill starts now without the old delay");
        queue.Add(90, now.AddMinutes(1));
        queue.Add(600, now.AddMinutes(1));
        queue.Collected();
        queue.Observe(2, 40, now.AddMinutes(2));
        Check(queue.End == now.AddSeconds(760) && !queue.Estimated, "replace active clock and retain known waiting duration once");
        queue.Collected();
        queue.Observe(3, 0, now.AddMinutes(3));
        Check(queue.End == now.AddSeconds(760) && queue.Estimated && queue.NeedsReading, "missing clock preserves a future estimate");
        queue.Observe(3, 120, now.AddMinutes(4));
        Check(queue.End == now.AddMinutes(6) && !queue.Estimated && !queue.NeedsReading,
            "a later inspection can recover the clock without another collection");
        queue.Collected();
        queue.Observe(4, 0, now.AddMinutes(13));
        Check(queue.End == default && !queue.Estimated, "empty queue also clears estimate flag");
    }
}
