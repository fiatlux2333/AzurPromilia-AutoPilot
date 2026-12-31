using System.Diagnostics;
using Apap.Windows;

namespace Apap.Desktop;

// Commands from other programs. The page owns the saved workflows, so it compiles and starts them as its own button does.
internal sealed partial class SessionController
{
    private readonly CancellationTokenSource _external = new();
    private CancellationTokenSource? _externalStart;

    internal void ListenExternal() => _ = Task.Run(() => ExternalPipe.ListenAsync(ReplyExternal, _external.Token));

    internal void CloseExternal() => _external.Cancel();

    private async Task<string> ReplyExternal(string line, CancellationToken cancel)
    {
        ExternalResult result;
        try
        {
            var command = JsonSerializer.Deserialize<ExternalCommand>(line, JsonFile.Options) ?? throw new DataError("cli.arguments");
            result = await await _app.Dispatcher.InvokeAsync(() => RunExternal(command, cancel));
        }
        catch (Exception error)
        {
            result = ExternalResult.Refused(error switch
            {
                DataError problem => problem.Key,
                OperationCanceledException => "error.cancelled",
                TimeoutException => "cli.page",
                _ => "app.error"
            });
            if (error is not DataError) Trace.TraceError("External command: {0}", error);
        }
        return JsonSerializer.Serialize(result, JsonFile.Options);
    }

    private async Task<ExternalResult> RunExternal(ExternalCommand command, CancellationToken cancel)
    {
        if (command.Data != null && !Path.GetFullPath(command.Data).TrimEnd('\\')
            .Equals(Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new DataError("cli.data");
        if (command.Action == "stop") return await StopExternal(cancel);
        if (_shell is not { } shell || _transition != null || _quitting) throw new DataError("session.guard.busy");
        if (command.Action == "exit")
        {
            // Closing a child session asks the user first, and another task may have started meanwhile.
            if (_local is not { Automating: false }) throw new DataError("settings.running");
            shell.Close();
            return new("done");
        }
        if (command.Action == "list")
        {
            var listed = await shell.AskPage(new { action = "list" }, cancel);
            return new("done", Workflows: listed.GetProperty("plans").Deserialize<ExternalPlan[]>(JsonFile.Options));
        }
        if (command.Action != "run") throw new DataError("cli.arguments");
        if (_externalStart != null) throw new DataError("settings.running");
        JsonElement started;
        using (var start = _externalStart = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            try { started = await shell.AskPage(new { action = "run", name = command.Name }, start.Token); }
            finally { _externalStart = null; }
        }
        return await FollowExternal(shell, started, cancel);
    }

    private sealed record FlowState(RunState State, FlowProgress? Workflow, FlowProgress? StoppedFlow, bool CodexActive = false);

    private async Task<ExternalResult> FollowExternal(Shell shell, JsonElement started, CancellationToken cancel)
    {
        var flow = started.GetProperty("flow").GetGuid();
        var progress = new FlowProgress(flow, started.GetProperty("plan").GetString()!, started.GetProperty("name").GetString()!,
            DateTimeOffset.Now, 0);
        string? outcome = null, problem = null;
        try
        {
            while (outcome == null)
            {
                await Task.Delay(500, cancel);
                var view = await shell.AskBackend<FlowState>("ping", new { }, cancel);
                outcome = ExternalResult.Outcome(flow, view.State, view.Workflow, view.StoppedFlow);
                progress = view.Workflow?.Id == flow ? view.Workflow : view.StoppedFlow?.Id == flow ? view.StoppedFlow : progress;
            }
        }
        catch (Exception error) when (error is not DataError)
        {
            // The window closed or the child session ended. The engine stops its task on either path.
            Trace.TraceError("External follow: {0}", error.GetType().Name);
            (outcome, problem) = ("failed", "cli.lost");
        }
        var steps = new List<ModuleLog>();
        try
        {
            // A page returns one extra row when more follow.
            for (int page = 0; problem == null; page++)
            {
                var items = await shell.AskBackend<ModuleLog[]>("flowLogs", new { id = flow, page }, cancel);
                steps.AddRange(items.Take(50));
                if (items.Length <= 50) break;
            }
        }
        catch (Exception error) when (error is DataError or TimeoutException or OperationCanceledException or IOException)
        {
            problem = "cli.steps";
        }
        if (outcome == "failed") problem ??= steps.LastOrDefault(s => s.Error.Length > 0)?.Error ?? "task.failed";
        return new(outcome, problem, null, progress.Name, progress.Plan, flow, progress.Started, progress.Finished ?? DateTimeOffset.Now,
            progress.Report?.Succeeded ?? 0, progress.Report?.Failed ?? 0, progress.Skipped, [.. steps]);
    }

    private async Task<ExternalResult> StopExternal(CancellationToken cancel)
    {
        bool starting = _externalStart != null;
        _externalStart?.Cancel();
        if (_shell is not { } shell) return new("done");
        // An idle stop would also clear the planned home visits.
        async Task<bool> Active()
        {
            var view = await shell.AskBackend<FlowState>("ping", new { }, cancel);
            return view.CodexActive || view.State is RunState.Running or RunState.Paused;
        }
        // A start already sent by the page is refused once the stop has advanced the control epoch.
        if (!await Active() && !starting) return new("done");
        Stop();
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(250, cancel);
            if (!await Active()) return new("done");
        }
        return new("failed", "cli.stopTimeout");
    }
}
