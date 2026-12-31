namespace Apap.Core;

/// <summary>One command from another program. The process that receives it only relays it to the workbench.</summary>
public sealed record ExternalCommand(string Action, string Name = "", bool Exit = false, string? Result = null, string? Data = null)
{
    // Null leaves the arguments to a normal start of the workbench.
    public static ExternalCommand? Parse(string[] args)
    {
        if (!args.Any(a => a is "--run" or "--stop" or "--list")) return null;
        string action = "", name = "";
        string? result = null, data = null;
        bool exit = false;
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            string Value() => ++i < args.Length && args[i].Trim().Length > 0 && !args[i].StartsWith("--", StringComparison.Ordinal)
                ? args[i] : throw new DataError("cli.arguments");
            switch (option)
            {
                case "--run" or "--stop" or "--list":
                    if (action != "") throw new DataError("cli.arguments");
                    action = option[2..];
                    if (action == "run") name = Value().Trim();
                    break;
                case "--exit": exit = true; break;
                case "--result": result = Value(); break;
                case "--data": data = Value(); break;
                default: throw new DataError("cli.arguments");
            }
        }
        if (exit && action != "run") throw new DataError("cli.arguments");
        return new(action, name, exit, result, data);
    }
}

public sealed record ExternalPlan(string Id, string Name);

/// <summary>Written to the result file and to standard output.</summary>
public sealed record ExternalResult(string Status, string? Error = null, string? Message = null, string? Workflow = null,
    string? PlanId = null, Guid? FlowId = null, DateTimeOffset? StartedAt = null, DateTimeOffset? FinishedAt = null,
    int? Succeeded = null, int? Failed = null, int? Skipped = null, ModuleLog[]? Steps = null, ExternalPlan[]? Workflows = null)
{
    // Callers branch on these numbers. Add new ones, never renumber.
    public int ExitCode => Status switch
    {
        "done" => 0, "partial" => 1, "failed" => 2, "stopped" => 3, "busy" => 4, _ => 5
    };

    public static ExternalResult Refused(string error) =>
        error switch
        {
            "settings.running" => new("busy", "cli.busy"),
            "error.cancelled" => new("stopped", error),
            _ => new("notStarted", error)
        };

    // Null while the workflow is still running or paused.
    public static string? Outcome(Guid id, RunState state, FlowProgress? current, FlowProgress? stopped)
    {
        if (stopped?.Id == id) return "stopped";
        // Something else took the view after the end, so the ending itself was not seen.
        if (current?.Id != id) return "failed";
        return state switch
        {
            RunState.Running or RunState.Paused => null,
            RunState.Done => current.Skipped > 0 || current.Report?.Failed > 0 ? "partial" : "done",
            RunState.Stopped => "stopped",
            _ => "failed"
        };
    }
}
