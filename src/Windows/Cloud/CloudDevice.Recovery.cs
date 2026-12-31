using System.Text.Json;

namespace Apap.Windows;

public sealed partial class CloudDevice
{
    private sealed record Recovery(long Started, long After, int Burst);
    private volatile Recovery? _recovery;
    private bool _recoverTask;
    private CloudInputBackoff _failures;

    // Called on the single input pump. Release continues independently of the task.
    private void AbortPending(long generation)
    {
        lock (_lifecycle)
        {
            if (!Current(generation)) return;
            Interlocked.Increment(ref _errors);
            if (_recoverTask)
            {
                long now = Environment.TickCount64;
                int settle = _failures.Fail(now, NetworkDelayMs);
                _recovery = new(now, now + settle, _failures.Count);
            }
            Invalidate();
        }
    }

    public bool RecoveringInput => _recovery != null;

    private async Task<string> ReconcileAsync(ICloudBrowser browser, long generation, CancellationToken cancel)
    {
        // Serialize a reset with new grants, including a takeover while the probe was pending.
        await _grant.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            double stamp;
            lock (_slot) stamp = _surfaceStamp;
            if (!Current(generation) || browser != _browser || !Ready) return "binding";
            var result = await browser.Page.EvaluateAsync($"window.__apapCloud?.recoverInput({Json(stamp)})", 1500, cancel).ConfigureAwait(false);
            return result is { ValueKind: JsonValueKind.String } text &&
                text.GetString() is "ready" or "held" or "focus" or "surface" ? text.GetString()! : "guard";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !cancel.IsCancellationRequested)
        {
            return ex.GetType().Name;
        }
        finally { _grant.Release(); }
    }

    // The engine calls this only between observations, with no retained frame.
    public async Task<bool> RecoverInputAsync(long owner, CancellationToken cancel, bool allowReconnect = false)
    {
        var fault = _recovery;
        if (fault == null) return false;
        string last = "";
        int retry = 250;
        while (_recovery == fault && owner == Volatile.Read(ref _owner) && !_closing)
        {
            cancel.ThrowIfCancellationRequested();
            long wait = fault.After - Environment.TickCount64;
            if (wait > 0) await Task.Delay((int)wait, cancel).ConfigureAwait(false);
            var browser = _browser;
            long generation = Volatile.Read(ref _generation);
            if (_recovery != fault || Volatile.Read(ref _owner) != owner) return false;
            long binding = Volatile.Read(ref _captureId);
            string status = "frame";
            if (!Connected || allowReconnect && StreamInterrupted) return false; // Let normal disconnect handling take over.
            if (browser != null && Ready && Interlocked.Read(ref _lastFrameAt) > fault.After)
            {
                if (!_held.IsEmpty)
                {
                    foreach (var press in _held.Values)
                    {
                        if (!Current(generation)) break;
                        await ReleaseAsync(press, false).WaitAsync(cancel).ConfigureAwait(false);
                    }
                }
                // A normal frame interval after the settle delay is not a second fault.
                bool resync = fault.Burst > 1 || Environment.TickCount64 - fault.After >= ReleaseTimeoutSeconds * 1000;
                status = _held.IsEmpty ? "ready" : "held";
                if (status == "ready" && resync)
                    status = await ReconcileAsync(browser, generation, cancel).ConfigureAwait(false);
                if (status == "ready")
                {
                    lock (_lifecycle)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (_owner != owner || _recovery != fault) return false;
                        if (browser == _browser && Current(generation) && binding == _captureId && Ready && _held.IsEmpty)
                        {
                            _pointer = null;
                            _recovery = null;
                        }
                    }
                    if (_recovery == null)
                    {
                        Report("cloud.inputReady", $"burst={fault.Burst} waitMs={Environment.TickCount64 - fault.Started}");
                        return resync;
                    }
                    status = "binding";
                }
            }
            if (status != last) Report("cloud.inputWait", status);
            last = status;
            await Task.Delay(retry, cancel).ConfigureAwait(false);
            retry = Math.Min(5000, retry * 2);
        }
        return false;
    }
}
