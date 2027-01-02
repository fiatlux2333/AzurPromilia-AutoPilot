using System.Diagnostics;
using System.Runtime.InteropServices;
using static Apap.Windows.WindowTarget;

namespace Apap.Windows;

public sealed partial class ManualMouse
{
    Func<Task<bool>>? _canControl;
    long _until;
    string? _reason;
    Action<string>? _report;
    Action? _handBack;

    public MouseStatus Status
    {
        get { lock (_gate) return new(Active, _reason, _windowCursor); }
    }

    public void Arm(nint control, Func<Task<bool>> canControl, Action<string> report,
        Func<int, int, long, Guid, Task<bool>> turn, Action handBack)
    {
        lock (_gate)
        {
            if (_disposed || control == 0 || _window != 0) throw new InvalidOperationException();
            _window = control;
            _root = GetAncestor(control, 2);
            _canControl = canControl;
            _report = report;
            _turn = turn;
            _handBack = handBack;
            _reason = "mouse.waitGame";
            new Thread(Watch) { Name = "APAP manual mouse", Priority = ThreadPriority.AboveNormal, IsBackground = true }.Start();
        }
    }

    public void HandBack()
    {
        lock (_gate)
        {
            Release();
            _canControl = null;
            var notify = _handBack;
            _handBack = null;
            notify?.Invoke();
        }
    }

    nint Mouse(int code, nuint message, nint data)
    {
        if (code == 0 && message == 0x200 && Active && (Marshal.ReadInt32(data, 12) & 1) == 0 &&
            TakeMotion(Marshal.PtrToStructure<Point>(data))) return 1;
        return CallNextHookEx(0, code, message, data);
    }

    void FailedAttempt(string reason, string? stage = null)
    {
        Release();
        _canControl = null;
        _reason = reason;
        string detail = $"preview.mouse reason={reason}";
        if (stage != null) detail += $" stage={stage}";
        _ = Task.Run(() => _report?.Invoke(detail));
    }

    // Both modes share the same game readiness probe. A switch invalidates
    // outstanding turns, but the probe remains valid for this takeover.
    async Task ObserveGame()
    {
        var probe = _canControl;
        if (probe == null) return;
        try
        {
            while (true)
            {
                long sent = Environment.TickCount64;
                lock (_gate) if (_disposed || _canControl == null) return;
                bool ready = await probe().ConfigureAwait(false);
                lock (_gate)
                {
                    if (_disposed || _canControl == null) return;
                    long now = Environment.TickCount64;
                    if (!Foreground()) { HandBack(); return; }
                    if (Active)
                    {
                        _until = MousePolicy.Renew(_until, sent, now);
                        if (_until == 0) { HandBack(); return; }
                        if (!ready)
                        {
                            // A launcher or login window receives ordinary RDP
                            // input until the foreground game is ready again.
                            Release();
                            _reason = "mouse.waitGame";
                        }
                    }
                    else
                    {
                        bool focus = Focused();
                        _reason = !ready ? "mouse.waitGame" : !focus ? "mouse.focus" : null;
                        if (MousePolicy.CanStart(ready, now - sent >= 500, Foreground(), focus, ButtonDown()))
                        {
                            if (!StartMode(sent + 1000, false)) return;
                        }
                    }
                }
                await Task.Delay(MousePolicy.RenewDelay(sent, Environment.TickCount64)).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Manual camera: {0}", ex.GetType().Name);
            lock (_gate) if (!_disposed && _canControl != null) FailedAttempt("mouse.turnFailed", "start");
        }
    }

    bool StartMode(long deadline, bool windowCursor)
    {
        using var dpi = new PhysicalPixels();
        if (!TryArea(out _client) || !Desktop().Contains(_client.Center))
        {
            FailedAttempt("mouse.bounds");
            return false;
        }
        var center = _client.Center;
        if (!GetClipCursor(out var clip) || clip != Desktop())
        {
            FailedAttempt("mouse.occupied");
            return false;
        }
        if (!TryArea(out var current) || current != _client)
        {
            FailedAttempt("mouse.bounds");
            return false;
        }
        if (!MousePolicy.CanStart(true, Environment.TickCount64 >= deadline, Foreground(), Focused(), ButtonDown()) ||
            !Hit(new(center.X, center.Y), _client) || !SetCursorPos(center.X, center.Y))
        {
            FailedAttempt("mouse.centerFailed");
            return false;
        }
        _until = deadline;
        AppDomain.CurrentDomain.ProcessExit += Exiting;
        if (!windowCursor)
        {
            _turnLease = Guid.NewGuid();
            _turnStop = new EventWaitHandle(false, EventResetMode.ManualReset, MousePolicy.TurnEvent(_turnLease), out bool created);
            if (!created)
            {
                FailedAttempt("mouse.turnFailed", "lease");
                return false;
            }
            _turnConfirmed = false;
            _relaying = true;
        }
        _windowCursor = windowCursor;
        _reason = null;
        _ = Task.Run(() => _report?.Invoke(windowCursor ? "preview.mouse path=window" : "preview.mouse path=worker"));
        return true;
    }
}
