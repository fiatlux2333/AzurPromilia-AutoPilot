using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ExternalRunChecks()
    {
        static bool Rejected(params string[] args)
        {
            try { ExternalCommand.Parse(args); return false; }
            catch (DataError error) { return error.Key == "cli.arguments"; }
        }
        Check(ExternalCommand.Parse([]) == null && ExternalCommand.Parse(["--data", "D:\\a"]) == null &&
            ExternalCommand.Parse(["--wait-parent", "1", "--data", "D:\\a"]) == null, "a normal start is not an external command");
        Check(ExternalCommand.Parse(["--run", " Daily ", "--exit", "--result", "o.json", "--data", "D:\\a"]) ==
            new ExternalCommand("run", "Daily", true, "o.json", "D:\\a"), "read every option of a run");
        Check(Rejected("--run") && Rejected("--run", "--exit") && Rejected("--run", " ") && Rejected("--stop", "--exit") &&
            Rejected("--run", "a", "--stop") && Rejected("--list", "extra") && Rejected("--list", "--result"),
            "reject missing values, unknown options and combined commands");

        var id = Guid.NewGuid();
        var flow = new FlowProgress(id, "p", "Daily", DateTimeOffset.UnixEpoch, 2);
        Check(ExternalResult.Outcome(id, RunState.Running, flow, null) == null &&
            ExternalResult.Outcome(id, RunState.Paused, flow, null) == null, "a paused workflow has not ended");
        Check(ExternalResult.Outcome(id, RunState.Done, flow, null) == "done" &&
            ExternalResult.Outcome(id, RunState.Done, flow with { Skipped = 1 }, null) == "partial" &&
            ExternalResult.Outcome(id, RunState.Done, flow with { Report = new(1, 1) }, null) == "partial" &&
            ExternalResult.Outcome(id, RunState.Failed, flow, null) == "failed", "skipped and failed steps are not a full success");
        Check(ExternalResult.Outcome(id, RunState.Running, flow with { Id = Guid.NewGuid() }, flow) == "stopped" &&
            ExternalResult.Outcome(id, RunState.Running, null, null) == "failed", "a later task never reports for the one it replaced");
        Check(ExternalResult.Refused("settings.running").ExitCode == 4 && ExternalResult.Refused("cli.notFound").ExitCode == 5 &&
            ExternalResult.Refused("error.cancelled").ExitCode == 3 && new ExternalResult("done").ExitCode == 0, "exit codes stay fixed");
    }
}
