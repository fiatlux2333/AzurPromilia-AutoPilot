using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

// 本地设备保留全局热键。运行设备只在工作台空闲且上一任务退出后切换。
internal sealed partial class Workbench
{
    private const int CloudStatusProbeMs = 900;
    private const int CloudEnterPollMs = 400;
    private const int CloudEnterClickGapMs = 3000;
    private const int CloudEnterMaxClicks = 3;
    private const int CloudEnterClickMs = 80;
    private const int CloudEnterClickMinMs = 1000;
    private const int CloudEnterClickMaxMs = 2500;
    private const int CloudEnterClickPollMs = 50;
    private volatile CloudDevice? _cloud;
    private volatile CloudDelay? _cloudDelay;

    private CloudDelay? NewCloudDelay() => _cloudDelay =
        _cloud is { } device && _settings.Cloud is { Enabled: true, DelayCompensation: true } && !_child
            ? new CloudDelay(() => device.NetworkDelayMs, _calibration.History, device.ProfileDirectory) : null;

    private object? DelayStatus(RunView state)
    {
        if (_cloud is not { } device || _settings.Cloud?.DelayCompensation != true) return null;
        bool tracking = device.Ready && state.State == RunState.Running &&
            state.Plugin is "patrol" or "farm" or "farm_shiny" or "egg" or "daily-chests";
        var delay = tracking ? _cloudDelay : null;
        int? feedbackMs = delay?.Recent == true ? delay.FeedbackMs : null;
        return new { NetworkMs = device.NetworkDelayMs, Tracking = tracking, FeedbackMs = feedbackMs, Active = feedbackMs.HasValue,
            Confidence = delay?.Confidence, Eligible = delay?.Eligible, Participated = delay?.Participated,
            Checks = delay?.Checks, Adjustments = delay?.Adjustments, MotionPercent = delay?.MotionPercent };
    }
    private long _cloudClickLease;
    private int _cloudStatusProbing;
    private CancellationTokenSource? _cloudStarting;
    private string? _cloudCommand;
    private volatile CloudWebHost? _cloudWeb;
    private System.Windows.Controls.Canvas? _cloudLayer;
    private CloudViewPlacement _cloudView;

    internal void AttachCloudLayer(System.Windows.Controls.Canvas? layer)
    {
        var previous = _cloudLayer;
        _cloudLayer = layer;
        if (ReferenceEquals(previous, layer)) return;
        var host = _cloudWeb;
        _cloudWeb = null;
        if (host is not null) _ = DisposeCloudHostAsync(host);
    }

    private static async Task DisposeCloudHostAsync(CloudWebHost host)
    {
        try { await host.DisposeAsync().ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    private CloudDevice? CreateCloud(Settings settings)
    {
        if (_child || settings.Cloud is not { Enabled: true } options) return null;
        var cloud = new CloudDevice(options.ProfileDirectory, start: cancel => StartCloudBrowserAsync(options.ProfileDirectory, cancel))
            { SampleNetworkDelay = options.DelayCompensation };
        cloud.CaptureLog += (key, detail) => _log.Add(key, detail);
        return cloud;
    }

    private void ConfigureLocalDevice()
    {
        var settings = _settings;
        if (_cloud is null)
        {
            _processTuning.Configure(settings.Device, settings.ExcludeFirstCore, settings.GamePriority);
            return;
        }
        var idle = new DeviceOptions(StopKey: settings.Device.StopKey);
        _local.Configure(idle);
        _local.ConfigureShortcuts([], OverlayShortcut);
        _processTuning.Configure(idle, false, null);
    }

    // Serialized with start/stop transitions by the settings command's _changes gate.
    private async Task UpdateCloudAsync()
    {
        _cloudDelay = null;
        var old = _cloud;
        var options = _child ? null : _settings.Cloud;
        if ((old != null) != (options?.Enabled == true) ||
            old != null && !string.Equals(old.ProfileDirectory, options?.ProfileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            _device.EmergencyRelease();
            if (old != null)
            {
                old.BeginStopCapture();
                await old.DisconnectAsync().ConfigureAwait(false);
                await old.WaitForCaptureAsync().ConfigureAwait(false);
                old.Dispose();
                _cloudWeb = null;
            }
            lock (_disposeGate)
            {
                if (_closed) { _cloud = null; return; }
                _cloud = CreateCloud(_settings);
            }
            lock (_control)
            {
                _deviceBound = false;
                _sample = null;
                // 仅作废旧设备回调，保留已登记的回访。
                _homeAlarm.NewRun();
                _cloudView = _cloudView with { Interactive = false };
            }
        }
        if (_cloud is { } current) current.SampleNetworkDelay = options?.DelayCompensation == true;
        ConfigureLocalDevice();
        if (_cloud is null)
            _local.ConfigureShortcuts(_overlayOptions.ActiveShortcuts, OverlayShortcut);
    }

    private async Task<ICloudBrowser> StartCloudBrowserAsync(string profileDirectory, CancellationToken cancel)
    {
        if (_cloudWeb is { IsOpen: true } existing) return existing;
        var previous = _cloudWeb;
        // Keep initialization offscreen until the latest slot can be applied on the UI thread.
        var host = await CloudWebHost.StartAsync(profileDirectory, _cloudLayer, cancel).ConfigureAwait(false);
        try
        {
            await host.AttachAsync(() =>
            {
                lock (_control)
                {
                    cancel.ThrowIfCancellationRequested();
                    _cloudWeb = host;
                    return _cloudView;
                }
            }, cancel).ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(_cloudWeb, host)) _cloudWeb = null;
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        if (previous is not null && !ReferenceEquals(previous, host))
            await previous.DisposeAsync().ConfigureAwait(false);
        return host;
    }

    internal object CloudStatus() => CloudStatusSnapshot(null, acquireFrame: false);

    internal async Task<object> CloudStatusAsync(CancellationToken cancel)
    {
        var cloud = _cloud;
        if (cloud is null || !cloud.Connected) return CloudStatus();
        if (Interlocked.CompareExchange(ref _cloudStatusProbing, 1, 0) != 0) return CloudStatus();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(CloudStatusProbeMs);
            CloudPhase phase;
            try { phase = await cloud.RefreshPhaseAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                cancel.ThrowIfCancellationRequested();
                return CloudStatus();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return CloudStatus();
            }

            return ReferenceEquals(_cloud, cloud) ? CloudStatusSnapshot(phase, acquireFrame: true) : CloudStatus();
        }
        finally
        {
            Volatile.Write(ref _cloudStatusProbing, 0);
        }
    }

    private object CloudStatusSnapshot(CloudPhase? observed, bool acquireFrame)
    {
        var cloud = _cloud;
        var status = cloud?.Status;
        var phase = observed ?? cloud?.Phase ?? CloudPhase.Unknown;
        using var frame = acquireFrame && phase == CloudPhase.Play && cloud is { Connected: true, Ready: true }
            ? cloud.Acquire()
            : null;
        long captureId = frame?.CaptureId ?? status?.CaptureId ?? 0;
        bool connected = cloud?.Connected ?? false;
        bool ready = connected && cloud?.Ready == true && phase == CloudPhase.Play && captureId != 0 &&
            (!acquireFrame || frame is { CaptureId: not 0 });
        return new
        {
            Enabled = cloud is not null,
            Connected = connected,
            Ready = ready,
            CaptureId = captureId,
            Fps = status?.Fps ?? 0,
            State = connected ? ready ? "device.live" : "device.starting" : "device.idle",
            Phase = phase.ToString(),
            PhaseKey = CloudBrowser.Key(phase),
            WaitKey = phase is CloudPhase.Loading or CloudPhase.Unknown ? CloudWaitKey(cloud) : "",
            Profile = cloud?.ProfileDirectory ?? _settings.Cloud?.ProfileDirectory ?? CloudSettings.DefaultProfile,
        };
    }

    internal async Task<object> CloudDisconnectAsync()
    {
        if (_cloud is not { } cloud) return CloudStatus();
        await cloud.DisconnectAsync().ConfigureAwait(false);
        _cloudWeb = null;
        lock (_control)
        {
            _cloudView = _cloudView with { Interactive = false };
            cloud.Interactive = false;
        }
        return CloudStatus();
    }

    internal bool MaskCloudPreview => UidMask.Enabled;
    internal byte[]? CloudPreview => MaskCloudPreview ? null : _cloud?.PreviewJpeg;

    internal (byte[] Bytes, string ContentType)? MaskedCloudPreview()
    {
        var bytes = _cloud?.MaskedPreview(static frame => Diagnostics.Thumbnail(frame, 960, maskUid: true));
        return bytes == null ? null : (bytes, "image/jpeg");
    }

    internal Task CloudViewAsync(int x, int y, int width, int height, bool interactive, bool muted, bool preview)
    {
        bool mirror = preview && !interactive && width > 0 && height > 0;
        CloudViewPlacement placement;
        lock (_control)
        {
            interactive = interactive && !Automating && !_closed && _cloud is { Connected: true };
            if (interactive != _cloudView.Interactive)
            {
                if (interactive) InvalidateControl();
                if (_cloud is { } cloud)
                {
                    cloud.Interactive = interactive;
                    cloud.EmergencyRelease();
                }
            }
            _cloudView = placement = mirror
                ? new CloudViewPlacement(0, 0, 0, 0, false, muted)
                : new CloudViewPlacement(x, y, width, height, interactive, muted);
        }
        _cloud?.SetPreview(mirror);
        if (_cloudWeb is { } host) host.Place(placement);
        return Task.CompletedTask;
    }

    private async Task PrepareCloudAsync(string command, int intent, CancellationToken cancel)
    {
        var cloud = _cloud ?? throw new DataError("cloud.notEnabled");
        bool revisit = command == "homeVisit";
        using var start = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        CloudWebHost? relock;
        lock (_control)
        {
            bool codex = command is "codexScanStart" or "codexFarmStart";
            if (_closed || intent != _intent || codex && _pendingCodex != (command, intent))
                throw new DataError("error.cancelled");
            // Preparation may reclaim the interactive surface and reconnect the stream.
            // Check ownership before either side effect; start still rechecks under this lock.
            if (_cloudStarting != null || (codex ? !SessionIdle : Automating))
                throw new DataError("settings.running");
            if (revisit && _cloudView.Interactive) throw new DataError("error.cancelled");
            relock = _cloudView.Interactive ? _cloudWeb : null;
            _cloudStarting = start;
            _cloudCommand = command;
        }
        try
        {
            if (command == "cloudConnect")
            {
                await cloud.OpenAsync(start.Token).ConfigureAwait(false);
                start.Token.ThrowIfCancellationRequested();
                return;
            }
            if (revisit)
            {
                start.CancelAfter(3000);
                await EnsureCloudReadyAsync(cloud, start.Token, revisit: true).ConfigureAwait(false);
            }
            else
            {
                await StartWithRetryAsync(async (attempt, token) =>
                {
                    if (relock is not null)
                        await relock.AttachAsync(() =>
                        {
                            lock (_control)
                            {
                                token.ThrowIfCancellationRequested();
                                if (_cloudView.Interactive) cloud.EmergencyRelease();
                                cloud.Interactive = false;
                                return _cloudView = _cloudView with { Interactive = false };
                            }
                        }, token).ConfigureAwait(false);
                    if (attempt != 0) await cloud.ReconnectAsync(token).ConfigureAwait(false);
                    await EnsureCloudReadyAsync(cloud, token).ConfigureAwait(false);
                }, start.Token).ConfigureAwait(false);
            }
            start.Token.ThrowIfCancellationRequested();
        }
        catch (DataError error)
        {
            _log.Add("cloud.phaseProbe", $"prepare failed={error.Key}");
            throw;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new DataError("error.cancelled");
        }
        finally
        {
            lock (_control)
            {
                _cloudStarting = null;
                _cloudCommand = null;
            }
        }
    }

    private static string CloudWaitKey(CloudDevice? cloud) => cloud?.SurfaceIssue switch
    {
        "occluded" => "cloud.wait.occluded",
        "outside" or "aspect" or "size" or "sourceAspect" => "cloud.wait.size",
        "guard" or "script" or "probeError" or "surfaceError" => "cloud.wait.page",
        "paused" => "cloud.wait.paused",
        "settling" => "cloud.wait.stable",
        _ => "cloud.wait.video",
    };

    // 仅由运行中的引擎在停止派发并释放输入后调用。超时和重试归引擎。
    private async Task RestartCloudGameAsync(CancellationToken cancel)
    {
        using var restart = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        CloudDevice cloud;
        lock (_control)
        {
            cancel.ThrowIfCancellationRequested();
            cloud = _cloud ?? throw new DataError("cloud.notEnabled");
            if (_closed || _interactive || _cloudView.Interactive || _cloudStarting != null || CodexActive ||
                !_settings.RestartFrozenGame || _engine.View(false, false).State != RunState.Running)
                throw new DataError("error.cancelled");
            _cloudStarting = restart;
            _cloudCommand = "cloudRestart";
        }
        try
        {
            await cloud.ReconnectAsync(restart.Token).ConfigureAwait(false);
            await EnsureCloudReadyAsync(cloud, restart.Token, restarting: true).ConfigureAwait(false);
            restart.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            lock (_control)
            {
                _cloudStarting = null;
                _cloudCommand = null;
            }
        }
    }

    private async Task EnsureCloudReadyAsync(CloudDevice cloud, CancellationToken cancel, bool revisit = false, bool restarting = false)
    {
        _log.Add("cloud.phaseProbe", $"prepare connected={cloud.Connected} phase={cloud.Phase} ready={cloud.Ready}");
        // 回访只观察现有串流，不打开浏览器、进入大厅或选择账号。
        if (!revisit)
        {
            cancel.ThrowIfCancellationRequested();
            var phase = await cloud.ConnectAsync(cancel).ConfigureAwait(false);
            if (phase != CloudPhase.Play)
                throw new DataError(phase is CloudPhase.Loading or CloudPhase.Unknown ? CloudWaitKey(cloud) : CloudBrowser.Key(phase));
        }

        // A login or queue can outlast the fast sampling window. Wake only once playback is available.
        cancel.ThrowIfCancellationRequested();
        cloud.PrepareForTask();
        await EnterWorldAsync(cloud, cancel, revisit, restarting).ConfigureAwait(false);
    }

    // 云连接就绪后若停在标题页，用云设备受控点击 startJourney 并等待 ap.world。状态轮询不调用这里。
    private async Task EnterWorldAsync(CloudDevice cloud, CancellationToken cancel, bool revisit, bool restarting)
    {
        if (!restarting && Automating) throw new DataError("settings.running");
        var assets = _library.Assets();
        var settings = _settings;
        using var vision = new GameVision(assets.VisualRoot, settings.GameLocale, GameDevice.ReadTextAsync,
            assets.ModelRoot, assets.Pages, settings.OcrEngine);
        long nextProbe = Environment.TickCount64 + 1500;
        long lastClick = 0;
        int clicks = 0;
        bool titleSeen = false;
        string? previousPage = null;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (!cloud.Connected) throw new DataError("cloud.notConnected");
            if (!revisit && Environment.TickCount64 >= nextProbe)
            {
                await cloud.RefreshPhaseAsync(cancel).ConfigureAwait(false);
                nextProbe = Environment.TickCount64 + 1500;
            }
            if (cloud.Phase is CloudPhase.Login or CloudPhase.Error or CloudPhase.Ended or CloudPhase.Outside)
                throw new DataError(CloudBrowser.Key(cloud.Phase));
            if (!revisit && cloud.Phase == CloudPhase.Loading && cloud.SurfaceIssue is ("occluded" or "paused"))
                throw new DataError(CloudWaitKey(cloud));
            using var frame = cloud.Acquire();
            if (frame is not { CaptureId: not 0 } current || Environment.TickCount64 - current.CapturedMs > 500)
            {
                await Task.Delay(CloudEnterPollMs, cancel).ConfigureAwait(false);
                continue;
            }
            if (previousPage is null)
                _log.Add("cloud.phaseProbe", $"first current frame id={current.CaptureId} ageMs={Environment.TickCount64 - current.CapturedMs}");
            var scene = await vision.ObserveAsync(current, null, revisit ? null : "ap.title", cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (!cloud.Ready || current.CaptureId != cloud.Status.CaptureId)
            {
                await Task.Delay(CloudEnterPollMs, cancel).ConfigureAwait(false);
                continue;
            }
            long now = Environment.TickCount64;
            if (previousPage != scene.Page)
            {
                previousPage = scene.Page;
                _log.Add("cloud.phaseProbe", $"scene={scene.Page}");
            }
            bool title = scene.Page == "ap.title" || scene.Hits.ContainsKey("startJourney");
            if (revisit)
            {
                if (title) break;
                if (scene.Page is not ("ap.loading" or "ap.unknown")) return;
            }
            else if (scene.Overlay != null || scene.Hits.ContainsKey("danger") ||
                     scene.Hits.ContainsKey("transportCost") || scene.Hits.ContainsKey("purchaseOffer"))
                throw new DataError("game.blocked");
            else if (scene is { Page: "ap.world", MiniMap: not null })
            {
                if (titleSeen || restarting) _log.Add("cloud.phaseProbe", "world reached");
                return;
            }
            else if (title)
            {
                if (!titleSeen) _log.Add("cloud.phaseProbe", "title detected");
                titleSeen = true;
                if (scene.Page == "ap.title" &&
                    scene.Hits.TryGetValue("startJourney", out var start) && clicks < CloudEnterMaxClicks &&
                    (clicks == 0 || now - lastClick >= CloudEnterClickGapMs))
                {
                    var phase = await cloud.ProbeAsync(cancel).ConfigureAwait(false);
                    if (phase is CloudPhase.Login or CloudPhase.Ended or CloudPhase.Error or CloudPhase.Outside)
                        throw new DataError(CloudBrowser.Key(phase));
                    if (phase == CloudPhase.Play)
                    {
                        var point = start.Center;
                        clicks++;
                        lastClick = now;
                        _log.Add("cloud.phaseProbe", $"enter=title try={clicks} click={point.X},{point.Y}");
                        await CloudClickAsync(cloud, point, current.CaptureId, restarting, cancel).ConfigureAwait(false);
                    }
                }
            }
            else if (!restarting && !titleSeen && scene.Page is not ("ap.loading" or "ap.unknown" or "ap.world"))
            {
                // 已在线且处于已识别的游戏菜单，保留原任务导航接手的行为。
                return;
            }
            await Task.Delay(CloudEnterPollMs, cancel).ConfigureAwait(false);
        }
        _log.Add("cloud.phaseProbe", $"entry unresolved page={previousPage} clicks={clicks}");
        throw new DataError("cloud.phase.unknown");
    }

    private async Task CloudClickAsync(CloudDevice cloud, Pixel point, long captureId, bool restarting, CancellationToken cancel)
    {
        // 引擎和图鉴使用正数租约。取消和 finally 都只能撤销本次临时点击。
        long runId = Interlocked.Decrement(ref _cloudClickLease);
        using var revoke = cancel.Register(() => cloud.Revoke(runId));
        try
        {
            lock (_control)
            {
                cancel.ThrowIfCancellationRequested();
                if (_closed || _cloudStarting is not { IsCancellationRequested: false } || _cloudView.Interactive || cloud != _cloud ||
                    (restarting ? _engine.View(false, false).State != RunState.Running : Automating))
                    throw new DataError("error.cancelled");
                cloud.SendEntryClick(runId, point, captureId, CloudEnterClickMs, cancel);
            }
            // 轮询确认按下并抬起；未看到按压时至少等 CloudEnterClickMinMs，给慢 CDP 留出派发时间。
            long started = Environment.TickCount64;
            bool sawPress = false;
            while (true)
            {
                bool held = cloud.Status.HeldCount > 0;
                if (held) sawPress = true;
                long elapsed = Environment.TickCount64 - started;
                if (sawPress && !held) break;
                if (!sawPress && elapsed >= CloudEnterClickMinMs) break;
                if (elapsed >= CloudEnterClickMaxMs) break;
                await Task.Delay(CloudEnterClickPollMs, cancel).ConfigureAwait(false);
            }
        }
        finally { cloud.Revoke(runId); }
    }

    private async Task CloudShutdownAsync()
    {
        if (_cloud is not null)
        {
            _local.Dispose();
            await _local.WaitForCaptureAsync().ConfigureAwait(false);
        }
        try
        {
            if (_cloud is not null) await _cloud.DisconnectAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_cloudWeb is { Disposed: false } host) await host.DisposeAsync().ConfigureAwait(false);
            _cloudWeb = null;
        }
    }
}
