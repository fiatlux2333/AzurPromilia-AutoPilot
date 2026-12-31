using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void RoundFaultChecks()
    {
        var faults = new RoundFaults();
        Check(faults.Record(true, false) == FaultAction.Retry && faults.Record(true, false) == FaultAction.Retry,
            "two local exceptions allow recovery");
        faults.Clear();
        Check(faults.Record(true, false) == FaultAction.Retry, "resume starts a fresh exception streak");
        faults.Record(true, false);
        Check(faults.Record(true, true) == FaultAction.Interrupted, "pause wins over a concurrent third exception");
        faults.Clear();
        faults.Record(false, false);
        faults.Record(true, false);
        Check(faults.Record(true, false) == FaultAction.Fail, "mixed capture and line exceptions cannot skip a line");
        faults.Clear();
        faults.Record(true, false);
        faults.Record(true, false);
        Check(faults.Record(true, false) == FaultAction.TrySkipLine, "three fresh local exceptions still reach line policy");
    }
}
