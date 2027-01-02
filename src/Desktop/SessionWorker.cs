using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    internal void RecordSession(string detail, bool failure = false) => _log.Add("session.event", detail, failure);
    internal void RecordExit(string source) => _log.Add("session.stop." + source, "Worker.shutdown");
    internal (string Game, string Launcher) SessionPaths => (_settings.GameExe, _settings.LauncherExe);
    internal Func<CancellationToken, Task>? PrepareMainDesktop { get; set; }
    internal bool IsolatePads => _settings.SessionPads;
    private int _loginPending = 1;
    private volatile bool _interactive;
    private volatile bool _takeoverConfirmed;
    internal volatile bool PreviewRequested;
    private sealed record ChildGameView(string Path, long WindowId, uint ProcessId, bool Letterboxed);
    private long _takeoverAt;
    private volatile ChildGameView? _childGame;

    private ChildGameView? ChildGame => _childGame is { } game && game.Path == _settings.GameExe ? game : null;

    private ChildGameView? ManualGame => _child && !_closed && _interactive && _takeoverConfirmed &&
        _cloud == null && ChildGame is { Letterboxed: false } game ? game : null;

    internal bool ManualMouseReady => ManualGame is { } game && ChildGameWindow.ManualTarget(game.WindowId, game.ProcessId);

    internal Task<bool> ManualTurn(int dx, int dy, long sampled, Guid lease, Func<bool> current)
    {
        if (ManualGame is not { } game || !current() || !MousePolicy.ValidTurn(dx, dy, sampled, Environment.TickCount64))
            return Task.FromResult(false);
        // InputLoop rechecks the grant and target immediately before delivery.
        // Never wait on the UI or the control lock from the input thread.
        int control = ControlEpoch;
        return _local.ManualTurn(game.WindowId, game.ProcessId, dx, dy, sampled, lease,
            () => current() && control == ControlEpoch && game == ManualGame && sampled >= Volatile.Read(ref _takeoverAt));
    }

    private bool SessionIdle => !_closed && !_updating && !_installingOcr &&
        !Automating && _engine.WhenStopped().IsCompleted;

    internal bool TrySessionIdle(bool switching)
    {
        lock (_control)
        {
            if (_maintaining || _commands != 0 || _changes.CurrentCount == 0 || !SessionIdle) return false;
            // Reserve under the same lock as TryHomeVisit, before the confirmation dialog.
            if (switching) _homeSuspended = true;
            return true;
        }
    }

    internal void CancelSessionSwitch()
    {
        lock (_control) _homeSuspended = false;
    }

    internal async Task MaintainAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        var gameWindow = _child ? new ChildGameWindow() : null;
        var dialogs = _child ? new ChildDialogMonitor() : null;
        long nextDialog = 0;
        long nextCheck = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try { Maintain(PreviewRequested); }
                catch (Exception error) { NoteFault(error); }
                if (dialogs != null && Environment.TickCount64 >= nextDialog)
                {
                    nextDialog = Environment.TickCount64 + 4000;
                    try
                    {
                        bool Enabled() => !_interactive && !_closed && _settings.SessionClean && !token.IsCancellationRequested;
                        lock (_control) { if (!Enabled()) dialogs.Reset(); }
                        if (Enabled() && dialogs.Check(send =>
                        {
                            lock (_control) return Enabled() && send();
                        }) is { } key) RecordSession(_text(key) + (key == "session.cleanSent" ? " kmenureg.exe 0xc0000142" : ""));
                    }
                    catch (Exception error)
                    {
                        nextDialog += 56000;
                        RecordSession($"session.clean {RecentLog.ExceptionDetail(error)}", true);
                    }
                }
                if (gameWindow == null || Environment.TickCount64 < nextCheck) continue;
                try
                {
                    string game = _settings.GameExe;
                    using var frame = _local.Acquire();
                    var result = gameWindow.Check(game, frame, resize =>
                    {
                        lock (_control)
                        {
                            if (_interactive || _homeSuspended || _maintaining || !SessionIdle ||
                                _commands != 0 || _changes.CurrentCount == 0 ||
                                token.IsCancellationRequested || game != _settings.GameExe) return;
                            resize();
                        }
                    }, out var dimensions, out var pictureEvent);
                    _childGame = gameWindow.WindowId == 0 ? null :
                        new(game, gameWindow.WindowId, gameWindow.ProcessId, gameWindow.LetterboxedWindow != 0);
                    nextCheck = Environment.TickCount64 + (result == false ? 30000 : 1000);
                    if (result.HasValue) RecordSession($"game.borderless={result.Value} {dimensions}", !result.Value);
                    if (pictureEvent is { } picture) _log.Add(picture.Key, picture.Detail);
                }
                catch (Exception error)
                {
                    nextCheck = Environment.TickCount64 + 30000;
                    RecordSession($"game.borderless.check {RecentLog.ExceptionDetail(error)}", true);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    internal void ReleaseSessionInput() => _device.EmergencyRelease();

    internal async Task PreviewLease(bool interactive, CancellationToken token)
    {
        lock (_control)
        {
            if (!interactive)
            {
                _takeoverConfirmed = false;
                _interactive = _homeSuspended = false;
                _nextHomeProbe = 0;
                return;
            }
            if (_interactive) return;
            if (_closed) throw new DataError("session.guard.busy");
            _intent++; // Also invalidate a start still resolving its resources.
            _codexStop?.Cancel();
            _communityStop?.Cancel();
            _engine.Pause();
            _takeoverConfirmed = false;
            _interactive = true;
        }
        // Wait for the input thread to process the revocation before admitting manual input.
        await _device.WaitForReleaseAsync(token);
    }

    internal void ConfirmTakeover()
    {
        lock (_control)
        {
            if (!_interactive || _closed) throw new DataError("error.cancelled");
            _engine.ConfirmTakeover();
            Volatile.Write(ref _takeoverAt, Environment.TickCount64);
            _takeoverConfirmed = true;
        }
    }
}

internal sealed partial class SessionRpc
{
    public static async Task<int> WorkerAsync(string[] args, string root, string content)
    {
        if (args is not ["--next-child", var name, var parent, var session, "--data", _, "--log-session", var logSession] ||
            !LogRetention.ValidSession(logSession) ||
            !name.StartsWith("ApapNext-", StringComparison.Ordinal) || !Guid.TryParseExact(name[9..], "N", out _) ||
            !int.TryParse(parent, out int pid) || !int.TryParse(session, out int sid)) return 2;
        try
        {
            using var host = new SessionPeer(pid);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
            using var urgent = new NamedPipeClientStream(".", name + "-stop", PipeDirection.InOut, Options);
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Task.WhenAll(pipe.ConnectAsync(lifetime.Token), urgent.ConnectAsync(lifetime.Token));
            SessionPipe.Verify(host, sid, pipe, urgent);
            await ReadReady(pipe, lifetime.Token);
            // Only the verified peer receives this fixed-size, pre-ready error packet.
            byte phase = 2;
            try
            {
                using var ownership = LockData(root);
                phase = 3;
                Program.LoadText();
                await using var w = new Workbench(root, content, Program.Text, child: true, logSession: logSession);
                phase = 1;
                try { await Serve(w, pipe, urgent, lifetime); }
                catch (Exception error)
                {
                    w.RecordSession($"{Program.Text("session.lost")} | Worker.{error.GetType().Name} CLR=0x{error.HResult:X8}", true);
                    throw;
                }
            }
            catch (Exception error) when (phase != 1)
            {
                byte[] packet = [phase, .. BitConverter.GetBytes(error.HResult)];
                await pipe.WriteAsync(packet, lifetime.Token);
                throw;
            }
            return 0;
        }
        catch (Exception error)
        {
            Trace.TraceError("Worker: {0} CLR=0x{1:X8}", error.GetType().Name, error.HResult);
            return 1;
        }
    }

    private static async Task Serve(Workbench w, Stream pipe, Stream urgent, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        using var output = new SemaphoreSlim(1, 1);
        int epoch = 0, completedEpoch = 0;
        // Only the controller can gracefully close windows on its own desktop.
        long sequence = 0;
        var clientChecks = new System.Collections.Concurrent.ConcurrentDictionary<long, TaskCompletionSource<string?>>();
        w.PrepareMainDesktop = async pulse =>
        {
            long id = Interlocked.Decrement(ref sequence);
            var done = clientChecks[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task Notify(string type)
            {
                var paths = w.SessionPaths;
                byte[] data = type == "closeClients" ? JsonSerializer.SerializeToUtf8Bytes(
                    new DesktopClients(paths.Game, paths.Launcher, Volatile.Read(ref completedEpoch), Environment.TickCount64 + 30000)) : [];
                await output.WaitAsync(token);
                try
                {
                    if (data.Length > 0) pulse.ThrowIfCancellationRequested();
                    await Write(pipe, new Header(id, data.Length, type, null), token);
                    if (data.Length > 0) await pipe.WriteAsync(data, token);
                }
                catch (OperationCanceledException) when (pulse.IsCancellationRequested) { throw; }
                catch { lifetime.Cancel(); throw; }
                finally { output.Release(); }
            }
            try
            {
                pulse.ThrowIfCancellationRequested();
                await Notify("closeClients");
                string? error;
                try { error = await done.Task.WaitAsync(TimeSpan.FromSeconds(30), pulse); }
                catch (OperationCanceledException) when (pulse.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    await Notify("cancelClose");
                    error = await done.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                    if (error != null) throw;
                }
                if (error != null) throw new DataError(error);
            }
            catch (TimeoutException)
            {
                if (!token.IsCancellationRequested) await Notify("cancelClose");
                pulse.ThrowIfCancellationRequested();
                throw new DataError("session.closeFailed");
            }
            finally
            {
                clientChecks.TryRemove(id, out _);
            }
        };
        using var acknowledgements = new SemaphoreSlim(1, 1);
        using var images = new SemaphoreSlim(2, 2);
        var admission = new Lock();
        bool Stale(Request r) => r.Epoch != Volatile.Read(ref epoch) ||
            r.Epoch != Volatile.Read(ref completedEpoch) || Environment.TickCount64 >= r.Until;
        using var onLoss = token.Register(w.ReleaseSessionInput);

        async Task Acknowledge(long id)
        {
            await acknowledgements.WaitAsync(token);
            try { await Write(urgent, new Header(id, 0, null, null), token); }
            catch { lifetime.Cancel(); throw; }
            finally { acknowledgements.Release(); }
        }

        async Task EmergencyLoop()
        {
            byte[] signal = new byte[1];
            var replies = new List<Task>();
            try
            {
                while (true)
                {
                    await urgent.ReadExactlyAsync(signal, token);
                    replies.RemoveAll(reply => reply.IsCompletedSuccessfully);
                    if (signal[0] == MarkSignal)
                    {
                        w.MarkAnomaly();
                        continue;
                    }
                    if (signal[0] == PulseSignal)
                    {
                        lifetime.CancelAfter(TimeSpan.FromSeconds(30));
                        // Keep reading stops even while an acknowledgement is pending.
                        replies.Add(Acknowledge(0));
                        continue;
                    }
                    if (signal[0] is not (StopSignal or ButtonSignal or FeedbackSignal or F11Signal or DisconnectSignal or ExitSignal)) throw new InvalidDataException();
                    int next = Interlocked.Increment(ref epoch);
                    w.ReleaseSessionInput();
                    bool feedback = signal[0] is FeedbackSignal or F11Signal;
                    string source = signal[0] switch
                    {
                        StopSignal => "F10", F11Signal => "F11", DisconnectSignal => "disconnect",
                        ExitSignal => "exit", _ => "button"
                    };
                    // Advance before admitting another start. Already admitted starts carry
                    // the previous Workbench intent, invalidated by SessionEmergency.
                    lock (admission)
                    {
                        if (signal[0] is DisconnectSignal or ExitSignal)
                        {
                            w.BeginShutdown();
                            w.RecordExit(source);
                        }
                        else if (signal[0] == ButtonSignal) w.Stop(source);
                        else w.SessionEmergency(feedback, source);
                        Volatile.Write(ref completedEpoch, next);
                    }
                    if (signal[0] == FeedbackSignal)
                    {
                        byte[] id = new byte[sizeof(long)];
                        await urgent.ReadExactlyAsync(id, token);
                        replies.Add(Acknowledge(BitConverter.ToInt64(id)));
                    }
                }
            }
            finally
            {
                lifetime.Cancel();
                await Task.WhenAll(replies);
            }
        }

        async Task Reply(Request request, Result result, string? error = null)
        {
            try
            {
                await output.WaitAsync(token);
                try
                {
                    // A minimized client still polls ticks without requesting a snapshot.
                    await Write(pipe, new Header(request.Id, result.Bytes.Length, result.Type, error,
                        request.Op == "tick" ? w.SpecialAlertAt : 0), token);
                    if (result.Bytes.Length != 0) await pipe.WriteAsync(result.Bytes, token);
                }
                finally { output.Release(); }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch { lifetime.Cancel(); throw; }
        }

        Workbench.CoverageSnapshot? sentCoverage = null;
        async Task Dispatch(Request r, int intent, string? rejection)
        {
            var value = r.Value;
            var result = new Result([]);
            try
            {
                token.ThrowIfCancellationRequested();
                if (rejection != null || Environment.TickCount64 >= r.Until) throw new DataError(rejection ?? "error.cancelled");
                switch (r.Op)
                {
                    case "clientsClosed":
                        if (clientChecks.TryGetValue(value.GetProperty("id").GetInt64(), out var check))
                            check.TrySetResult(value.GetProperty("error").GetString());
                        break;
                    case "sessionLog":
                        w.RecordSession(value.GetProperty("detail").GetString()!, value.GetProperty("failure").GetBoolean());
                        break;
                    case "preview": await w.PreviewLease(value.GetBoolean(), token); break;
                    case "previewReady": w.ConfirmTakeover(); break;
                    case "manualMouse":
                        result = new(w.ManualMouseReady ? [1] : [0]);
                        break;
                    case "manualTurn":
                        bool sent = await w.ManualTurn(value.GetProperty("dx").GetInt32(), value.GetProperty("dy").GetInt32(),
                            value.GetProperty("sampled").GetInt64(), value.GetProperty("lease").GetGuid(),
                            () => !token.IsCancellationRequested && !Stale(r));
                        result = new(sent ? [1] : [0]);
                        break;
                    case "launchGame":
                        w.LaunchSessionGame(() =>
                        {
                            // Commit only after path checks and process enumeration. Once
                            // admitted, the OS launch must not hold up emergency release.
                            lock (admission)
                            {
                                token.ThrowIfCancellationRequested();
                                if (Stale(r))
                                    throw new DataError("error.cancelled");
                            }
                        });
                        break;
                    case "tick":
                        if (value.GetProperty("paint").GetBoolean())
                        {
                            // A timed-out dispatch can finish late. Only the exact tick accepted by the page is reusable.
                            bool full = value.GetProperty("fullLogs").GetBoolean();
                            var prior = Volatile.Read(ref sentCoverage);
                            if (full || prior?.Tick != value.GetProperty("coverageAck").GetInt64()) prior = null;
                            var snapshot = w.Snapshot(true, prior, out var coverage, full, r.Id);
                            long? coverageTick = coverage?.Tick == r.Id ? r.Id : null;
                            result = new(JsonSerializer.SerializeToUtf8Bytes(new { @event = "tick", data = snapshot, coverageTick }, JsonFile.Options));
                            Volatile.Write(ref sentCoverage, coverage);
                        }
                        break;
                    case "invoke":
                        string command = value.GetProperty("command").GetString()!;
                        var data = await w.InvokeAsync(command, value.GetProperty("body"),
                            value.TryGetProperty("file", out var file) ? file.GetString() : null, intent, token);
                        result = new(JsonSerializer.SerializeToUtf8Bytes(new { id = value.GetProperty("id"), ok = true, data }, JsonFile.Options));
                        break;
                    case "image":
                        await images.WaitAsync(token);
                        try
                        {
                            if (Environment.TickCount64 >= r.Until) throw new DataError("error.cancelled");
                            result = await Render(w, new Uri(value.GetString()!), token);
                            await Reply(r, result);
                            return;
                        }
                        finally { images.Release(); }
                    case "pause": break;
                    default: throw new InvalidDataException();
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                string key = w.NoteFault(error, r.Op == "invoke" ? value.GetProperty("command").GetString() ?? r.Op : r.Op);
                if (r.Op == "launchGame")
                {
                    if (value.ValueKind == JsonValueKind.True)
                        w.RecordSession($"{Program.Text("session.launch")} | {Program.Text(key)} | {key} CLR=0x{error.HResult:X8}", true);
                    result = new(Encoding.UTF8.GetBytes(key));
                }
                else if (r.Op == "invoke")
                    result = new(JsonSerializer.SerializeToUtf8Bytes(new { id = value.GetProperty("id"), ok = false, error = key }));
                else { await Reply(r, result, key); return; }
            }
            await Reply(r, result);
        }

        var jobs = new List<Task> { Task.Run(EmergencyLoop), w.MaintainAsync(token) };
        try
        {
            lifetime.CancelAfter(TimeSpan.FromSeconds(30));
            await pipe.WriteAsync(new byte[] { 1 }, token);
            while (true)
            {
                var request = await Read<Request>(pipe, token);
                token.ThrowIfCancellationRequested();
                if (request.Op == "exit")
                {
                    w.ReleaseSessionInput();
                    w.BeginShutdown();
                    await Acknowledge(request.Id);
                    w.RecordSession("Worker.exit.ack");
                    return;
                }

                // Capture ordering synchronously, before scheduling slow WebView work.
                int intent = 0;
                string? rejection = null;
                if (request.Op == "tick") w.PreviewRequested = request.Value.GetProperty("preview").GetBoolean();
                if (request.Op is "invoke" or "pause")
                {
                    string command = request.Op == "invoke" ? request.Value.GetProperty("command").GetString()! : request.Op;
                    lock (admission)
                    {
                        if (command is "start" or "explore" or "codexScanStart" or "codexFarmStart" or "communityRun" or "resume" &&
                            Stale(request)) rejection = "error.cancelled";
                        else if (command is "feedbackMark" or "stop") rejection = "error.cancelled";
                        else try { intent = w.ReceiveControl(command); }
                        catch (DataError error) { rejection = error.Key; }
                    }
                }
                jobs.RemoveAll(job => job.IsCompletedSuccessfully);
                jobs.Add(Task.Run(() => Dispatch(request, intent, rejection)));
            }
        }
        finally
        {
            w.ReleaseSessionInput();
            w.BeginShutdown(); // Also fence starts and reservations on pipe loss or heartbeat expiry.
            lifetime.Cancel();
            long start = Environment.TickCount64;
            w.RecordSession("Worker.drain.begin");
            try { await Task.WhenAll(jobs); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { w.RecordSession($"Worker.drain.end ms={Environment.TickCount64 - start}"); }
        }
    }

    private static async Task<Result> Render(Workbench w, Uri uri, CancellationToken token)
    {
        var image = SessionResource.Parse(uri) ?? throw new UnauthorizedAccessException();
        if (image.Generated)
            return await image.Generate(w, token) is { } item && item.Bytes.Length <= MaxPayload
                ? new(item.Bytes, item.ContentType) : new([]);
        string? file = image.FilePath(w);
        if (file == null) return new([]);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = stream.Length;
        if (length > MaxPayload) return new([]);
        byte[] bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, token);
        return new(bytes, image.ContentType);
    }
}
