using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.Home;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void HomeQueueChecks(DateTimeOffset now, Job job)
    {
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
