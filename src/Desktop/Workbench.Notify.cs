using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

// A new notification needs an id here, its switch in the settings tab and one Notify call.
internal sealed partial class Workbench
{
    private const string PatrolReport = "patrol.report", PatrolEmpty = "patrol.empty", SpecialFind = "special.find";
    private static readonly TimeSpan NotifyGrace = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource _notifyStop = new();
    private readonly Lock _notifyGate = new();
    private Task _notifying = Task.CompletedTask;
    // Discovery callbacks and the journal writer must never wait for settings I/O.
    private readonly Lock _notifySettingsGate = new();
    private int _notifyRevision;

    private NotifyOptions NotifySettings()
    {
        lock (_notifySettingsGate) return NotificationStore.Read(_root);
    }

    private async Task<object> NotifyCommand(string command, JsonElement body, CancellationToken cancel)
    {
        if (command == "farmNotifications")
            return await _notifications.CommandAsync(Body<FarmNotifications.Edit>(body), cancel).ConfigureAwait(false);
        if (command == "testNotify")
        {
            var target = Body<NotifyTarget>(body).Resolve(NotifySettings());
            await SendNotice(target, new("test", _text("notify.testTitle"), _text("notify.testText"),
                [new(_text("notify.testTitle"), AtlasTiles.SamplePicture())]), cancel).ConfigureAwait(false);
        }
        else if (command == "setNotify")
        {
            var next = Body<NotifyOptions>(body);
            if (next.Targets is not { Length: <= 10 } || next.Targets.Any(t => t == null)) throw new DataError("error.json");
            lock (_notifySettingsGate)
            {
                var saved = NotificationStore.Read(_root);
                next = next with { Targets = [.. next.Targets.Select(t => t.Resolve(saved))] };
                NotificationStore.Save(_root, next.Checked());
                Interlocked.Increment(ref _notifyRevision);
            }
        }
        return NotificationStore.View(NotifySettings());
    }

    /// <summary>Send in the background. The content is only built when a destination wants the event.</summary>
    private void Notify(string id, Func<CancellationToken, Task<Notice?>> create)
    {
        lock (_notifyGate)
        {
            var previous = _notifying;
            int revision = Volatile.Read(ref _notifyRevision);
            _notifying = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    if (_notifyStop.IsCancellationRequested) return;
                    var options = NotifySettings();
                    if (revision != Volatile.Read(ref _notifyRevision) ||
                        options.Targets.Length == 0 || !options.Events.Contains(id)) return;
                    if (await create(_notifyStop.Token).ConfigureAwait(false) is not { } notice || !options.Events.Contains(notice.Event)) return;
                    var current = NotifySettings();
                    if (!current.Events.Contains(id) || !current.Events.Contains(notice.Event)) return;
                    await Task.WhenAll(options.Targets.Intersect(current.Targets).DistinctBy(t => (t.Kind, t.Address)).Select(async target =>
                    {
                        try { await SendNotice(target, notice, _notifyStop.Token).ConfigureAwait(false); }
                        catch (Exception error) when (error is DataError or OperationCanceledException) { /* Logged by SendNotice. */ }
                    })).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_notifyStop.IsCancellationRequested) { }
                catch (DataError error) when (error.Key == "notify.storage") { _log.Add(error.Key, failure: true); }
                catch (Exception error) { NoteFault(error, "notify"); }
            });
        }
    }

    private async Task SendNotice(NotifyTarget target, Notice notice, CancellationToken cancel)
    {
        string detail = $"event={notice.Event} kind={target.Kind} pictures={notice.Pictures.Length}";
        try
        {
            if (target.Kind == "email")
                await EmailNotifications.SendAsync(target, notice, cancel).ConfigureAwait(false);
            else await Notifications.SendAsync(target, notice, cancel).ConfigureAwait(false);
            _log.Add("notify.sent", detail);
        }
        catch (Exception error) when (error is DataError or OperationCanceledException)
        {
            string reason = (error as DataError)?.InnerException?.Message ?? error.GetType().Name;
            _log.Add((error as DataError)?.Key ?? "error.cancelled", $"{detail} {reason}", failure: true);
            throw;
        }
    }

    private Task FinishNotifications()
    {
        _notifyStop.CancelAfter(NotifyGrace);
        lock (_notifyGate) return _notifying;
    }

    private void ReportPatrol(long after, long through, bool stopped) => Notify(PatrolReport, async cancel =>
    {
        await _journal.FlushAsync(cancel).ConfigureAwait(false);
        return PatrolNotice(after, through, stopped);
    });

    private void ReportFarmFind(FarmFind find)
    {
        if (find.Action is not ("skip" or "pause")) return;
        _notifications.Post(find.Map, find.Action, find.Evidence);
        ReportFind(find.Id, []);
    }

    // Farm records have committed. Only a patrol review may still be waiting for evidence.
    private void ReportFind(long? discoveryId, string[] tracks) => Notify(SpecialFind, async cancel =>
    {
        FindView? view = null;
        string map = "";
        int attempts = discoveryId.HasValue ? 1 : 8;
        for (int i = 0; i < attempts && view?.Shot == null; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!discoveryId.HasValue) await Task.Delay(1000, cancel).ConfigureAwait(false);
            var found = _journal.ReadDiscoveries().FirstOrDefault(m =>
                m.Item.Kind == "discovery.special" && (discoveryId.HasValue
                    ? m.Item.Id == discoveryId : tracks.Contains(m.Proof?.Track)));
            if (found == null) continue;
            if (found.Item.Review == "falsePositive") return null;
            map = found.Item.MapId;
            bool rough = found.Proof?.Estimate is { } span && span.Start != span.End;
            view = View(_kiboResources.Single(found, KiboCatalog), found.Item, KiboCatalog(map), NotifyAssets(map), rough);
        }
        string title = _text("notify.found");
        if (view == null) return new(SpecialFind, title, "", []);
        title += " · " + view.Name;
        string area = _text("atlas." + map);
        return new(SpecialFind, title, $"{area} · {view.Place}",
            view.Picture is { } jpeg ? [new($"{area} · {view.Name}", jpeg, view.Place)] : [])
            { Brief = view.Picture == null ? null : "" };
    });

    private sealed record FindView(string Name, string Place, byte[]? Shot, byte[]? Picture);

    private GameAssets? NotifyAssets(string map)
    {
        try { return _library.AssetsFor(map); }
        catch (Exception error) when (error is DataError or JsonException or IOException or UnauthorizedAccessException)
        {
            NoteFault(error, "notify");
            return null;
        }
    }

    private FindView View(DiscoverySnapshot snapshot, Discovery item, KiboMap catalog, GameAssets? assets, bool rough = false)
    {
        var info = _kiboResources.Detail(_root, catalog, KiboResources.Lookup(_journal, snapshot, item.Id, item.MapId));
        var habitat = _kiboResources.Association(catalog, snapshot, item).Habitat;
        string name = habitat?.Label ?? info.Sites.FirstOrDefault()?.Label ?? _text("notify.unknownKibo");
        bool located = !snapshot.Unlocated(item);
        var near = located ? assets?.NearestTeleport(item.Position) : null;
        string place = !located ? _text("notify.unlocated") : near is { } tp
            ? _text(rough ? "notify.nearRough" : "notify.near").Replace("{name}", tp.Label + (assets!.BossStarts.Any(b => b.Label == tp.Label) ? _text("notify.bossTeleport") : ""))
                .Replace("{way}", _text("notify.way" + tp.Compass)).Replace("{n}", tp.Meters.ToString())
            : $"x {item.Position.X:F0}, y {item.Position.Y:F0}";
        // The stationary check gives the clearest view of the icon.
        var evidence = info.Evidence.Where(e => e.Icon != null).OrderByDescending(e => e.Reason == "kibo.passed")
            .ThenByDescending(e => e.World).FirstOrDefault() ?? info.Evidence.FirstOrDefault();
        byte[]? shot = evidence == null ? null : KiboImage(new Uri(evidence.Url).AbsolutePath);
        if (shot == null && item.SceneImage is { Length: > 0 } image) shot = FoundPreview(image, mini: true);
        return new(name, place, shot, _tiles.FindPicture(located ? assets : null, item.Position, near?.At, shot, evidence?.Icon));
    }

    private Notice? PatrolNotice(long after, long through, bool stopped)
    {
        var runs = _journal.RunsBetween("patrol", after, through);
        if (runs.Count == 0) return null;
        var snapshot = _kiboResources.PatrolFinds(_journal, runs.Select(r => r.Batch).Distinct(), KiboCatalog);
        var finds = snapshot.Rows.Where(d => d.Review != "falsePositive" && d.Kind is "discovery.special" or "discovery.suspectSpecial").ToArray();
        int suspects = finds.Count(d => d.Kind == "discovery.suspectSpecial");
        string Fill(string key, object value) => _text(key).Replace("{n}", value.ToString());
        string title = $"{Fill("notify.patrolTitle", GameDay.Of(runs[0].Started).ToString("MM-dd"))} · " +
            (finds.Length == 0 ? _text("notify.patrolNone") : Fill("notify.patrolCount", finds.Length)) +
            (suspects > 0 ? Fill("notify.patrolSuspects", suspects) : "");
        List<string> text = [], brief = [];
        var pictures = new List<NotifyPicture>();
        int number = 0, group = 0;
        foreach (string map in runs.Select(r => r.MapId).Distinct())
        {
            var found = finds.Where(d => d.MapId == map).OrderBy(d => d.Time).ToArray();
            string area = _text("atlas." + map);
            text.Add($"{area} · {Fill("notify.patrolCount", found.Length)}");
            brief.Add($"**{area}** · {Fill("notify.patrolCount", found.Length)}");
            var catalog = KiboCatalog(map);
            var assets = found.Length == 0 ? null : NotifyAssets(map);
            foreach (var item in found)
            {
                var view = View(snapshot, item, catalog, assets);
                string name = view.Name + (item.Kind == "discovery.suspectSpecial" ? _text("notify.suspect") : "");
                text.Add($"{++number}. {name} · {view.Place}");
                brief.Add(view.Picture == null ? text[^1] : $"`{number}` {name}");
                if (view.Picture is { } jpeg) pictures.Add(new($"{number} · {area} · {name}", jpeg, view.Place, group));
            }
            group++;
        }
        var notes = new List<string>();
        int missed = runs.GroupBy(r => (r.Batch, r.Slot)).Count(g => !g.Any(r => r.Status == "task.done"));
        if (missed > 0) notes.Add(Fill("notify.patrolMissed", missed));
        if (stopped) notes.Add(_text("notify.patrolStopped"));
        return new(finds.Length == 0 ? PatrolEmpty : PatrolReport, title, string.Join('\n', text.Concat(notes)), [.. pictures])
            { Brief = string.Join('\n', brief.Concat(notes)) };
    }
}
