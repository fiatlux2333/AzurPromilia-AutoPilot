using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.Home;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private HomeHub CreateHome(GameSession game, Job job, HomeBuildings buildings, Action<HomeVisit> arm, long generation)
    {
        if (job.Building == 0) return new(game, job, buildings, _homeSchedule, arm);
        string module = job.Home!.Modules.Single();
        HomeVisit[] pending;
        lock (_control) pending = _homeAlarm.Pending(module, job.Community);
        var attempted = pending.Where(v => v.Number == job.Building || job.VisitNests?.Contains(v.Number) == true).ToArray();
        return new(game, job, buildings, _homeSchedule, arm, pending.Select(v => v.Number).ToArray(), () =>
        {
            lock (_control) return _homeAlarm.Defer(generation, attempted, DateTimeOffset.UtcNow);
        });
    }

    private long _nextHomeProbe;
    private bool _homeSuspended;
    private bool HomeVisitDue => !_homeSuspended && !_interactive && _homeAlarm.Due is { } due &&
        due <= DateTimeOffset.UtcNow && Environment.TickCount64 >= _nextHomeProbe && SessionIdle;

    private void TryHomeVisit()
    {
        int intent;
        long generation;
        lock (_control)
        {
            if (!HomeVisitDue) return;
            if (_cloud is { } cloud ? _cloudView.Interactive || !cloud.Connected || cloud.Phase != CloudPhase.Play
                : _local.Status.CaptureId == 0) return;
            if (!_changes.Wait(0)) return;
            intent = _intent;
            generation = _homeAlarm.Generation;
        }
        // _changes 同时覆盖后台准备和启动，退出时由 WaitForCommands 等待释放。
        _ = Task.Run(() => RunHomeVisitAsync(intent, generation));
    }

    private async Task RunHomeVisitAsync(int intent, long generation)
    {
        try
        {
            if (!FilterCommunityVisits(generation, out var deferred)) return;
            Job[] dueJobs;
            lock (_control)
            {
                if (intent != _intent || !HomeVisitDue) return;
                dueJobs = _homeAlarm.DueGroup(DateTimeOffset.UtcNow, generation);
            }
            dueJobs = ReadyVisits(dueJobs, deferred).Where(VerifyIdleVisit).ToArray();
            if (dueJobs.Length == 0 || CheckOcr(_settings).Blocked) return;
            if (_cloud is not null)
                await PrepareCloudAsync("homeVisit", intent, CancellationToken.None).ConfigureAwait(false);
            else if (!await HomeGameReadyAsync().ConfigureAwait(false)) return;
            lock (_control)
                if (intent != _intent || generation != _homeAlarm.Generation || !HomeVisitDue) return;
            Start(dueJobs, intent, null, revisit: true);
            _log.Add("hatch.waking");
        }
        catch (DataError error) when (error.Key == "error.cancelled") { }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _log.Add("hatch.wakeFailed", error.Message);
        }
        finally
        {
            lock (_control)
                if (intent == _intent) _nextHomeProbe = Environment.TickCount64 + 15000;
            _changes.Release();
        }
    }

    // A launcher, login screen or loading frame is not an invitation to send input.
    private async Task<bool> HomeGameReadyAsync()
    {
        using var frame = _local.Acquire();
        if (frame is not { CaptureId: not 0 }) return false;
        var assets = _library.Assets();
        using var vision = new GameVision(assets.VisualRoot, _settings.GameLocale, GameDevice.ReadTextAsync,
            assets.ModelRoot, assets.Pages, _settings.OcrEngine);
        var scene = await vision.ObserveAsync(frame, null, "ap.home", _shotStop.Token).ConfigureAwait(false);
        return frame.CaptureId == _local.Status.CaptureId && scene.Page is not ("ap.title" or "ap.loading" or "ap.unknown") &&
            scene.Overlay != "ap.reconnect" && !scene.Hits.ContainsKey("startJourney");
    }

    // Package changes are idle commands. Fence even a worker that has not armed its first visit yet.
    private void RevokeCommunityPlans(CommunityShelf shelf)
    {
        long generation;
        lock (_control) generation = _homeAlarm.NewRun();
        FilterCommunityVisits(generation, out _, shelf);
    }

    // Filter one visit at a time before waking the device. Create rechecks each job at execution.
    private bool VerifyIdleVisit(Job job)
    {
        if (job.Community == null) return true;
        try { VerifyCommunityPlan(job); return true; }
        catch (DataError error) { _log.Add("hatch.wakeFailed", error.Key); return false; }
    }

    private static Job[] ReadyVisits(Job[] jobs, HashSet<CommunityBinding> deferred) =>
        deferred.Count == 0 ? jobs : jobs.Where(j => j.Community == null || !deferred.Contains(j.Community)).ToArray();

    private bool FilterCommunityVisits(long generation, out HashSet<CommunityBinding> deferred,
        CommunityShelf? shelf = null)
    {
        deferred = [];
        HomeVisit[] snapshot;
        lock (_control)
        {
            if (generation != _homeAlarm.Generation) return false;
            snapshot = _homeAlarm.Visits;
        }
        var kept = CheckVisitApprovals(snapshot, shelf, false, deferred);
        lock (_control) return _homeAlarm.TryPrune(generation, snapshot, kept);
    }

    private Job[] DueHomeVisits(long generation)
    {
        bool Available() => !_closed && !_homeSuspended && !_interactive &&
            Environment.TickCount64 >= _nextHomeProbe && generation == _homeAlarm.Generation;
        lock (_control)
            if (!Available() || _homeAlarm.Due is not { } at || at > DateTimeOffset.UtcNow) return [];
        if (!FilterCommunityVisits(generation, out var deferred)) return [];
        lock (_control)
        {
            if (!Available()) return [];
            var due = _homeAlarm.DueGroup(DateTimeOffset.UtcNow, generation);
            if (due.Length > 0) _nextHomeProbe = Environment.TickCount64 + 15000;
            return ReadyVisits(due, deferred);
        }
    }

    private HomeVisit[]? _savedVisits;
    private void RestoreVisits(HomeIndex index, long? generation = null)
    {
        lock (_control) generation ??= _homeAlarm.Generation;
        var stored = index.Visits ?? [];
        var community = index.CommunityVisits ?? [];
        var valid = stored.Concat(community.Where(v => v?.Job?.Community != null))
            .Where(v => v is { Number: > 0 and <= 400, Job.Home: not null } &&
            HomeHub.Accepts(v.Job) && v.Job.Home.Repeats(v.Module)).ToArray();
        var kept = CheckVisitApprovals(valid, null, true, []);
        lock (_control)
        {
            _savedVisits = null;
            if (_homeAlarm.Generation != generation) return;
            _homeAlarm.Restore(kept);
            // Rewrite legacy mixed arrays even if every grant is still valid.
            if (kept.Length == stored.Length + community.Length && !stored.Any(v => v.Job.Community != null))
                _savedVisits = _homeAlarm.Visits;
        }
    }

    private void SaveHomeIndex()
    {
        var current = _homeSchedule.Index;
        HomeVisit[] visits;
        lock (_control) visits = _homeAlarm.Visits;
        if (ReferenceEquals(current, _savedIndex) && ReferenceEquals(visits, _savedVisits)) return;
        try
        {
            // Older clients ignore CommunityVisits and cannot replay them as ordinary visits.
            var community = visits.Where(v => v.Job.Community != null).ToArray();
            JsonFile.Save(IndexFile, current with
            {
                Visits = community.Length == 0 ? visits : visits.Where(v => v.Job.Community == null).ToArray(),
                CommunityVisits = community.Length == 0 ? null : community
            });
            _savedIndex = current;
            _savedVisits = visits;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError) { SaveFault("home", ex); }
    }
}
