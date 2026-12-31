using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Apap.Core;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    public static bool MatchesProcessName(string game, string name) =>
        Path.GetFileNameWithoutExtension(game).Equals(WindowTarget.NormalizeProcessName(name), StringComparison.OrdinalIgnoreCase);

    // The external launcher has its own locale, independent of the in-game client.
    public sealed record LauncherRule(string Locale, string Label, double Left, double Top, double Width, double Height);

    /// <summary>Only the launcher can start the game. The caller owns the deadline.</summary>
    public static async Task LaunchOfficialAsync(string game, string launcher, LauncherRule rule, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var client = ValidateClientPath(game);
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        bool Running() => FindLocalClient(client, session, false, out _);

        var starter = ValidateClientPath(launcher);
        if (starter.Path.Equals(client.Path, StringComparison.OrdinalIgnoreCase)) throw new DataError("settings.sameExe");
        while (!ClientLaunch.TryEnter()) await Task.Delay(50, cancel).ConfigureAwait(false);
        try
        {
            if (Running()) return;
            // A tray-resident launcher has processes but no visible main window. Request it once per attempt.
            if (!FindLocalClient(starter, session, true, out var existing) || existing.Handle == 0)
                StartExecutable(starter.Path, cancel.ThrowIfCancellationRequested);
        }
        finally { ClientLaunch.Exit(); }

        if (!OcrResources.Available(rule.Locale)) throw new DataError("ocr.required");
        nint focused = 0;
        int clicks = 0;
        long nextClick = 0;
        while (true)
        {
            await Task.Delay(500, cancel).ConfigureAwait(false);
            if (Running()) return;
            if (clicks >= 3 || Environment.TickCount64 < nextClick) continue;
            if (!FindLocalClient(starter, session, true, out var window) || window.Handle == 0) continue;
            if (!window.Foreground || window.Width <= 0 || window.Height <= 0)
            {
                if (clicks == 0 && focused != window.Handle && WindowTarget.IsOriginal(window.Handle, window.ProcessId))
                {
                    cancel.ThrowIfCancellationRequested();
                    focused = window.Handle;
                    WindowTarget.TryFocus(new(WindowId: window.Handle));
                }
                continue;
            }

            // Acquire again after OCR. Never reuse a hit after a window change or for a retry.
            if (await LauncherButtonAsync(window, rule, cancel).ConfigureAwait(false) is not { } first ||
                await LauncherButtonAsync(window, rule, cancel).ConfigureAwait(false) is not { } latest ||
                !first.Contains(latest.Center)) continue;
            if (Running()) return;
            if (!ClickLauncher(window, latest.Center, starter.Path, session, cancel)) continue;
            clicks++;
            nextClick = Environment.TickCount64 + 15000;
        }
    }

    private static bool FindLocalClient((string Path, string Launcher) target, int session, bool needWindow,
        out Client window)
    {
        window = default;
        bool found = false;
        var processes = Process.GetProcessesByName(target.Launcher);
        using var dpi = new WindowTarget.PhysicalPixels();
        try
        {
            foreach (var process in processes)
            {
                uint pid = (uint)process.Id;
                if (process.SessionId != session) continue;
                if (!MatchesLocalClient(pid, target.Path, session))
                {
                    if (process.HasExited) continue;
                    throw new DataError("device.clientRunning");
                }
                if (!needWindow) return true;
                found = true;
                if (!WindowTarget.TryMeasure(process.MainWindowHandle, out var candidate) || candidate.ProcessId != pid)
                    continue;
                if (candidate.Foreground || window.Handle == 0 ||
                    (long)candidate.Width * candidate.Height > (long)window.Width * window.Height)
                    window = candidate;
                if (candidate.Foreground) break;
            }
            return found;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static bool MatchesLocalClient(uint pid, string path, int session)
    {
        using var handle = OpenProcess(0x1000, false, pid);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 87) return false; // Exited during enumeration.
            throw new Win32Exception(error);
        }
        var image = new StringBuilder(32768);
        int size = image.Capacity;
        if (!ProcessIdToSessionId(pid, out uint current) || !QueryFullProcessImageNameW(handle, 0, image, ref size))
        {
            int error = Marshal.GetLastWin32Error();
            if (Exited(handle)) return false;
            throw new Win32Exception(error);
        }
        return current == session && path.Equals(image.ToString(), StringComparison.OrdinalIgnoreCase) && !Exited(handle);
    }

    private static async Task<PixelRect?> LauncherButtonAsync(Client window, LauncherRule rule, CancellationToken cancel)
    {
        using var frame = LauncherFrame(window, cancel);
        if (frame == null) return null;
        var area = new PixelRect((int)(window.Width * rule.Left), (int)(window.Height * rule.Top),
            (int)(window.Width * rule.Width), (int)(window.Height * rule.Height));
        var lines = await ReadTextAsync(frame, area, rule.Locale, cancel).ConfigureAwait(false);
        if (lines.Count == 0)
        {
            // Tighten the crop when the edge of the play icon interferes with line detection.
            int inset = area.Width / 10;
            lines = await ReadTextAsync(frame, new(area.X + inset, area.Y, area.Width - 2 * inset, area.Height),
                rule.Locale, cancel).ConfigureAwait(false);
        }
        if (lines.Count != 1 || lines[0].Text.Replace(" ", "") != rule.Label) return null;
        var bounds = lines[0].Bounds;
        // Blue-to-cyan fill on both sides of the caption, clear of the play icon and menu.
        bool Blue(int x)
        {
            if (x < 0 || x >= frame.Width) return false;
            int i = bounds.Center.Y * frame.Stride + x * 4;
            var pixels = frame.Pixels;
            return pixels[i] > 185 && pixels[i + 1] > 115 && pixels[i] - pixels[i + 2] > 75;
        }
        int margin = window.Width / 80;
        return bounds.Width > 0 && bounds.Height > 0 && Blue(bounds.X - margin) && Blue(bounds.Right + margin)
            ? bounds : null;
    }

    private static Frame? LauncherFrame(Client window, CancellationToken cancel)
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        // Rounded transparent corners fail the desktop exposure check. Use window-only sources.
        foreach (var mode in new[] { CaptureMode.Wgc, CaptureMode.PrintWindow })
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var source = Capture.Open(mode, window);
                long until = Environment.TickCount64 + 900;
                do
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!window.Foreground || !WindowTarget.TryMeasure(window.Handle, out var now) || now != window)
                        return null;
                    using var frame = source.Read(window, 0);
                    if (frame != null && frame.Content.Width > 0) return frame.Retain();
                    cancel.WaitHandle.WaitOne(15);
                } while (Environment.TickCount64 < until);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                // As in CaptureOnce, retry an unavailable source with the next window channel.
            }
        }
        return null;
    }

    private static bool ClickLauncher(Client window, Pixel point, string path, int session, CancellationToken cancel)
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        if (!MatchesLocalClient(window.ProcessId, path, session) ||
            !WindowTarget.TryMeasure(window.Handle, out var now) || now != window) return false;
        var screen = new WindowTarget.Point(window.X + point.X, window.Y + point.Y);
        nint handle = WindowFromPoint(screen);
        if (WindowTarget.RootAt(screen) != window.Handle || !WindowTarget.TryMeasure(handle, out var child) ||
            child.ProcessId != window.ProcessId || !window.Foreground) return false;
        var local = new Pixel(screen.X - child.X, screen.Y - child.Y);
        if (child.Clamp(local) != local || WindowFromPoint(screen) != handle) return false;
        var input = new NativeInput();
        cancel.ThrowIfCancellationRequested();
        input.Move(child, InputChannel.PostMessage, local);
        try { input.Button(child, InputChannel.PostMessage, local, PointerButton.Left, up: false); }
        finally { input.Button(child, InputChannel.PostMessage, local, PointerButton.Left, up: true); }
        return true;
    }

    [DllImport("user32")]
    private static extern nint WindowFromPoint(WindowTarget.Point point);
}
