namespace Apap.Core;

public sealed partial class Engine
{
    private Job? _visitJob;

    // Unexpected scheduler/cleanup faults must escape the parent activity's retry policy.
    private sealed class VisitFault(Exception cause) : Exception("home.visitFailed", cause);

    private async Task VisitAtBoundary(Func<Job, IActivity> create, CancellationToken lifetime, RunContext? interrupted = null)
    {
        var due = _dueVisits;
        if (due == null) return;
        lifetime.ThrowIfCancellationRequested();
        try
        {
            // The workbench takes its own control lock here, outside _gate.
            foreach (var job in due())
            {
                var visit = new RunContext(Interlocked.Increment(ref _id), _journal, _log, _send)
                {
                    Plugin = job.Plugin, Interrupted = interrupted,
                    AttemptDetail = $"visit=1 parent={interrupted?.Id} module={job.Home?.Modules.FirstOrDefault()}" +
                        $" building={job.Building} nests={string.Join(",", job.VisitNests ?? [])}"
                };
                (RunContext?, string, int, int) prior;
                while (true)
                {
                    lock (_gate)
                    {
                        lifetime.ThrowIfCancellationRequested();
                        if (_state == RunState.Running)
                        {
                            prior = (_run, _label, _count, _round);
                            RevokeLocked();
                            _run = visit;
                            _visitJob = job;
                            (_label, _count, _round) = ("", 0, 1);
                            break;
                        }
                    }
                    // Keep the already selected group if pause raced the due check.
                    await Task.Delay(70, lifetime).ConfigureAwait(false);
                }
                try
                {
                    await ExecuteVisit(job, visit, create, lifetime).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                    {
                        // Start may already have replaced this worker's state while it drained.
                        if (_run == visit)
                        {
                            _visitJob = null;
                            (_run, _label, _count, _round) = prior;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lifetime.ThrowIfCancellationRequested();
            throw new VisitFault(ex);
        }
    }

    private async Task ExecuteVisit(Job job, RunContext visit, Func<Job, IActivity> create, CancellationToken lifetime)
    {
        long start = visit.NowMs;
        string result = "task.failed";
        _log.Add("hatch.waking", visit.LogContext);
        try
        {
            lifetime.ThrowIfCancellationRequested();
            IActivity created;
            try { created = create(job); }
            catch (DataError ex)
            {
                lifetime.ThrowIfCancellationRequested();
                visit.Fail(ex.Key, RecentLog.ExceptionDetail(ex));
                return;
            }
            using var activity = created;
            visit.MapId = activity.MapId;
            var display = (activity.Label, activity.Count);
            lock (_gate)
            {
                lifetime.ThrowIfCancellationRequested();
                (_label, _count) = display;
            }
            try
            {
                var outcome = await ExecuteRound(activity, visit, lifetime, false).ConfigureAwait(false);
                result = TerminalStatus(outcome!.Value);
            }
            finally
            {
                RevokeIfCurrent(visit);
            }
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            result = "task.failed";
            visit.Fail("task.exception", RecentLog.ExceptionDetail(ex));
            throw;
        }
        finally
        {
            if (lifetime.IsCancellationRequested) result = "task.stopped";
            _log.Add(result, $"{visit.LogContext} actions={visit.Live.CompletedActions} ms={visit.NowMs - start} reason={visit.FailureReason}",
                failure: result == "task.unavailable" && visit.FailureReason.Length == 0);
        }
    }
}
