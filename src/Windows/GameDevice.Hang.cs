using System.Runtime.InteropServices;
using System.Text;
using Apap.Core;
using Microsoft.Win32.SafeHandles;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    private sealed record ClientIdentity(nint Window, uint Pid, long Created);
    private ClientIdentity? _hungClient;

    public bool ClientMatches(string game)
    {
        nint window = (nint)_status.WindowId;
        return BoundForeground(window, false) && WindowTarget.TryMeasure(window, out var client) &&
            MatchesTarget(client, game) && BoundForeground(window, false);
    }

    // Capture can restart without changing the window or its owner.
    public bool ClientHung(string game)
    {
        var current = CheckHungClient(game);
        var previous = Interlocked.Exchange(ref _hungClient, current);
        if (current == null) return false;
        if (previous == null || previous == current) return true;
        Interlocked.CompareExchange(ref _hungClient, null, current);
        return false;
    }

    private bool BoundForeground(nint window, bool requireHung)
    {
        var binding = _status;
        return !_shutdown && (requireHung || binding.CaptureId != 0) && binding.WindowId == window && window != 0 &&
            WindowTarget.GetForegroundWindow() == window && (!requireHung || IsHungAppWindow(window));
    }

    private ClientIdentity? CheckHungClient(string game)
    {
        nint window = (nint)_status.WindowId;
        if (!BoundForeground(window, true) ||
            GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0 || pid == Environment.ProcessId)
            return null;

        using var process = OpenProcess(0x101000, false, pid); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !GetProcessTimes(process, out long created, out _, out _, out _)) return null;
        var client = new ClientIdentity(window, pid, created);
        return MatchesHungClient(process, client, game) ? client : null;
    }

    private bool MatchesHungClient(SafeProcessHandle process, ClientIdentity client, string game)
    {
        if (string.IsNullOrWhiteSpace(game) || !Path.IsPathFullyQualified(game) ||
            !game.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(game).Contains("launcher", StringComparison.OrdinalIgnoreCase)) return false;

        string name = WindowTarget.NormalizeProcessName(_options.ProcessName);
        if (name.Length == 0 || !name.Equals(Path.GetFileNameWithoutExtension(game), StringComparison.OrdinalIgnoreCase))
            return false;

        int size = game.Length + 1;
        var path = new StringBuilder(size);
        return ProcessIdToSessionId(client.Pid, out uint session) &&
            ProcessIdToSessionId((uint)Environment.ProcessId, out uint own) && session == own &&
            QueryFullProcessImageNameW(process, 0, path, ref size) &&
            game.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase) &&
            WaitForSingleObject(process, 0) == 258 && WindowTarget.IsOriginal(client.Window, client.Pid) &&
            BoundForeground(client.Window, true);
    }

    // The caller owns opt-in and the sustained hang interval. Pin the sampled process across both stages.
    public async Task CloseHungClientAsync(string game, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var client = Interlocked.Exchange(ref _hungClient, null) ?? throw new DataError("session.closeFailed");
        using var process = OpenProcess(0x101000, false, client.Pid);
        if (process.IsInvalid || !GetProcessTimes(process, out long created, out _, out _, out _) ||
            created != client.Created || !MatchesHungClient(process, client, game))
            throw new DataError("session.closeFailed");

        cancel.ThrowIfCancellationRequested();
        // Avoid leaving a queued WM_CLOSE for a client that recovers after the request.
        _ = SendMessageTimeoutW(client.Window, 0x0010, 0, 0, 2, 500, out _);

        // Normal shutdown may destroy the window before the process exits. Keep waiting,
        // but never escalate after observing recovery, loss of focus or a different binding.
        bool stillHung = true;
        long deadline = Environment.TickCount64 + 10_000;
        while (!ConfirmedExit(process))
        {
            cancel.ThrowIfCancellationRequested();
            stillHung = stillHung && BoundForeground(client.Window, true) &&
                WindowTarget.IsOriginal(client.Window, client.Pid);
            if (Environment.TickCount64 >= deadline) break;
            await Task.Delay(100, cancel).ConfigureAwait(false);
        }
        if (ConfirmedExit(process)) return;

        cancel.ThrowIfCancellationRequested();
        if (!stillHung) throw new DataError("session.closeFailed");
        using var stop = OpenProcess(1, false, client.Pid); // PROCESS_TERMINATE
        if (stop.IsInvalid || !CompareObjectHandles(process, stop) ||
            !MatchesHungClient(process, client, game))
        {
            if (ConfirmedExit(process)) return;
            throw new DataError("session.closeFailed");
        }

        cancel.ThrowIfCancellationRequested();
        if (!TerminateProcess(stop, 1) && !ConfirmedExit(process)) throw new DataError("session.closeFailed");
        deadline = Environment.TickCount64 + 3000;
        while (!ConfirmedExit(process))
        {
            if (Environment.TickCount64 >= deadline) throw new DataError("session.closeFailed");
            await Task.Delay(100, cancel).ConfigureAwait(false);
        }
    }

    private static bool ConfirmedExit(SafeProcessHandle process) => WaitForSingleObject(process, 0) switch
    {
        0 => true,
        258 => false,
        _ => throw new DataError("session.closeFailed")
    };

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l,
        uint flags, uint timeout, out nuint result);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint ms);
    [DllImport("kernel32.dll")]
    internal static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited,
        out long kernel, out long user);
}
