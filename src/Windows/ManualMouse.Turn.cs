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

    // In window mode RDP receives ordinary motion. Only replace moves crossing
    // an edge, so there is no desktop-wide cursor restriction to undo on exit.
    bool TakeMotion(Point proposed)
    {
        lock (_gate)
        {
            if (!Active) return false;
            if (_windowCursor && _client.Contains(new(proposed.X, proposed.Y))) return false;
            long now = Environment.TickCount64;
            if (now >= _until || !Foreground() || !Focused() ||
                !GetCursorPos(out var current) || !Hit(current, _client))
            {
                HandBack();
                return false;
            }
            if (_windowCursor)
            {
                var edge = MousePolicy.ClampToWindow(_client, new(proposed.X, proposed.Y));
                if ((current.X == edge.X && current.Y == edge.Y) || SetCursorPos(edge.X, edge.Y)) return true;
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
