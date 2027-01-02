using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class SessionRpc
{
    private int _turnPending;

    internal async Task<bool> ManualTurn(int dx, int dy, long sampled, Guid lease)
    {
        int epoch = Epoch;
        if (lease == Guid.Empty || !MousePolicy.ValidTurn(dx, dy, sampled, Environment.TickCount64) ||
            Interlocked.CompareExchange(ref _turnPending, 1, 0) != 0) return false;
        try
        {
            var reply = await Call("manualTurn", new { dx, dy, sampled, lease }, 15, epoch,
                optionalReply: true, sampled: sampled).ConfigureAwait(false);
            return epoch == Epoch && reply.Bytes is [1];
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        finally { Volatile.Write(ref _turnPending, 0); }
    }

    internal async Task<bool> ManualMouseReady()
    {
        var report = await Call("manualMouse", null, 15, optionalReply: true).ConfigureAwait(false);
        return report.Bytes is [1];
    }
}

internal sealed partial class SessionController
{
    private ManualMouse? _manualMouse;
    private int _mouseVersion;

    internal MouseStatus MouseStatus(Shell shell)
    {
        if (shell != _shell || _remote == null || _host == null || _lost)
            throw new DataError("session.disconnected");
        return _manualMouse?.Status ?? new MouseStatus(false);
    }

    private void ArmMouse(Shell shell, SessionRpc worker, ChildHost host, nint parent)
    {
        nint target = host.ManualInputWindow(parent);
        if (target == 0) throw new DataError("session.disconnected");
        var mouse = _manualMouse = new ManualMouse();
        worker.EpochChanged += mouse.HandBack;
        mouse.Arm(target, worker.ManualMouseReady, detail => _ = LogPreview(worker, detail, false),
            worker.ManualTurn, () => shell.Dispatcher.InvokeAsync(() =>
            {
                // A queued F12 from a closed viewer must not release a later takeover.
                if (_manualMouse == mouse && _shell == shell && _remote == worker && _host == host && !_lost)
                    _ = HandBackAsync(shell, worker, host);
            }, System.Windows.Threading.DispatcherPriority.Send));
    }

    // Invalidate every outstanding takeover or resize before waiting for
    // either the view gate or the host's launch/stdio gate.
    private bool ReleaseInput(ChildHost? host)
    {
        CloseMouse();
        _viewGeneration++;
        _placing?.Cancel();
        try
        {
            host?.ReleaseManualInput();
            return true;
        }
        catch (Exception error)
        {
            if (_remote is { } worker) _ = LogPreview(worker, $"preview.release hr=0x{error.HResult:X8}", true);
            return false;
        }
    }

    private async Task HandBackAsync(Shell shell, SessionRpc worker, ChildHost host)
    {
        _preview = Preview.Reserved;
        bool locked = ReleaseInput(host);
        try { shell.FocusSessionPage(); }
        catch (Exception error) { _ = LogPreview(worker, $"preview.focus hr=0x{error.HResult:X8}", true); }
        // Native input is closed independently of the page, including while
        // it is busy launching a client. Keep the worker blocked until then.
        if (locked) shell.SendSessionRelease();
        await _viewGate.WaitAsync();
        try
        {
            if (_remote != worker || _host != host || _preview != Preview.Reserved) return;
            if (!locked)
            {
                await RollbackPreview(host, worker);
                if (_shell == shell) shell.SendSessionRelease();
            }
            else
            {
                await worker.Ask("preview", false);
                _preview = Preview.ReadOnly;
            }
        }
        catch (Exception error)
        {
            _ = LogPreview(worker, $"preview.releaseFailed hr=0x{error.HResult:X8}", true);
            Lost(worker);
        }
        finally { _viewGate.Release(); }
    }

    private void CloseMouse()
    {
        if (_manualMouse is not { } mouse) return;
        if (_remote != null) _remote.EpochChanged -= mouse.HandBack;
        _manualMouse = null;
        mouse.Dispose();
    }
}
