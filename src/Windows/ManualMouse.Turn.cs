using System.Diagnostics;
using static Apap.Windows.WindowTarget;

namespace Apap.Windows;

public sealed partial class ManualMouse
{
    Func<int, int, long, Guid, Task<bool>>? _turn;
    Guid _turnLease;
    EventWaitHandle? _turnStop;
    volatile bool _relaying;
    bool _turnPending;
    bool _turnConfirmed;
    int _dx, _dy;
    long _sampled;

    // The physical cursor stays at its last position. Returning true consumes
    // this move so the embedded RDP control cannot also send it as an absolute move.
    bool TakeMotion(Point proposed)
    {
        lock (_gate)
        {
            if (!_relaying) return false;
            long now = Environment.TickCount64;
            if (now >= _until || !Foreground() || !Focused() ||
                !GetCursorPos(out var current) || !Hit(current, _client))
            {
                HandBack();
                return false;
            }
            if (_dx == 0 && _dy == 0) _sampled = now;
            _dx += proposed.X - current.X;
            _dy += proposed.Y - current.Y;
            if (!_turnPending && (_dx != 0 || _dy != 0))
            {
                _turnPending = true;
                int generation = _generation;
                Guid lease = _turnLease;
                _ = Task.Run(() => SendTurns(generation, lease));
            }
            return true;
        }
    }

    async Task SendTurns(int generation, Guid lease)
    {
        string stage = "sample";
        try
        {
            while (true)
            {
                // Coalesce high polling rates. Never wait for IPC in the mouse callback.
                await Task.Delay(8).ConfigureAwait(false);
                int dx, dy;
                long sampled;
                lock (_gate)
                {
                    if (generation != _generation) return;
                    if (_dx == 0 && _dy == 0) { _turnPending = false; return; }
                    (dx, dy, sampled) = (_dx, _dy, _sampled);
                    _dx = _dy = 0;
                    long now = Environment.TickCount64;
                    if (!Focused() || !Foreground() || now >= _until) { HandBack(); return; }
                    stage = "sample";
                    if (!MousePolicy.ValidTurn(dx, dy, sampled, now)) break;
                }
                stage = "worker";
                if (!await _turn!(dx, dy, sampled, lease).ConfigureAwait(false)) break;
                lock (_gate)
                {
                    if (generation != _generation) return;
                    if (_turnConfirmed) continue;
                    _turnConfirmed = true;
                }
                _report?.Invoke("preview.mouse path=worker firstMove=accepted");
            }
        }
        catch (Exception ex) { Trace.TraceWarning("Manual turn: {0}", ex.GetType().Name); }
        lock (_gate) if (generation == _generation) FailedAttempt("mouse.turnFailed", stage: stage);
    }
}
