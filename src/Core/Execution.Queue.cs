namespace Apap.Core;

public sealed partial class Engine
{
    private enum QueueResult { Done, Failed, UnresolvedLines }

    private async Task<QueueResult> ExecuteQueue(Job[] jobs, CancellationToken lifetime, Func<Job, IActivity> create,
        int first = 0, int? count = null, FlowProgress? flow = null, Action<ModuleLog, bool>? report = null)
    {
        int? end = first + count;
        while (true)
        {
            var started = DateTimeOffset.UtcNow;
            var (result, restart) = await ExecuteBatch(GameDay.Of(started), jobs, lifetime, create,
                first, count, flow, report).ConfigureAwait(false);
            if (restart == null) return result;
            // ExecuteBatch has released the input lease and closed the prior journal batch.
            // A rollover is not a route failure. Reload resume marks and reset rounds/retries.
            first = restart.Value;
            count = end - first;
            _log.Add("task.dayRestart", $"start={started:O} route={jobs[first].RouteId}");
        }
    }

    // The interval of a task that loops on its own. Whatever is already past is not waited for.
    private async Task RoundInterval(RunContext run, int seconds, CancellationToken lifetime, Func<Job, IActivity> create)
    {
        long deadline = (run.FirstEndedMs ?? run.NowMs) + seconds * 1000L;
        run.Stage("task.interval", seconds.ToString());
        long nextVisitCheck = 0;
        while (run.NowMs < deadline)
        {
            while (Paused(lifetime)) await Task.Delay(70, lifetime).ConfigureAwait(false);
            // Visits share the original cooldown; never restart the timer after returning home.
            if (run.NowMs >= nextVisitCheck && run.NowMs < deadline)
            {
                await VisitAtBoundary(create, lifetime).ConfigureAwait(false);
                nextVisitCheck = run.NowMs + 1000;
            }
            long left = deadline - run.NowMs;
            if (left <= 0) break;
            run.Status("task.interval");
            await Task.Delay((int)Math.Min(left, 200), lifetime).ConfigureAwait(false);
        }
    }
}
