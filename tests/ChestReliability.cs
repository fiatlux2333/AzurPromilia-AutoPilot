using Apap.Core;
using Apap.Plugins.DailyChests;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ChestReliability()
    {
        Check(new ChestProgress(0, 0).Summarize(ChestEnd.Normal) == (StepResult.Done, 0, 0),
            "empty plan publishes zero skips");
        Check(new ChestProgress(1, 0).Summarize(ChestEnd.Normal) == (StepResult.Done, 1, 0),
            "segment-final checkpoint counts without another waypoint");
        Check(new ChestProgress(0, 2).Summarize(ChestEnd.Normal) == (StepResult.Unavailable, 2, 2),
            "all skipped");
        Check(new ChestProgress(1, 2).Summarize(ChestEnd.Normal) == (StepResult.Partial, 3, 2),
            "completed and skipped checkpoints");
        Check(new ChestProgress(0, 0).Summarize(ChestEnd.Blocked) is (StepResult.Unavailable, 0, null),
            "blocked before progress has no skip output");
        Check(new ChestProgress(0, 1).Summarize(ChestEnd.Blocked) is (StepResult.Unavailable, 1, null),
            "a prior skip alone cannot earn partial completion");
        Check(new ChestProgress(1, 0).Summarize(ChestEnd.Blocked) == (StepResult.Partial, 1, 0),
            "an empty sweep counts as completed and the interrupted point stays pending");
        Check(new ChestProgress(1, 1).Summarize(ChestEnd.Blocked) == (StepResult.Partial, 2, 1),
            "only confirmed skips are published on partial completion");
        var interrupted = new ChestProgress(1, 1, TouchdownPending: true);
        Check(interrupted.Summarize(ChestEnd.Blocked) is (StepResult.Unavailable, 2, null),
            "a mandatory touchdown remains fatal during re-observation even after prior completion");
        Check((interrupted with { TouchdownPending = false }).Summarize(ChestEnd.Blocked) == (StepResult.Partial, 2, 1),
            "leaving the reset waypoint restores ordinary transit failure handling");
        Check(new ChestProgress(1, 1).Summarize(ChestEnd.RequiredStepFailed) is (StepResult.Unavailable, 2, null),
            "mandatory escape failure preserves progress without downgrading the failure");
    }
}
