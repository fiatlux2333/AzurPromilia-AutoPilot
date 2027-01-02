using System.Runtime.InteropServices;
using System.Text;
using Apap.Core;

namespace Apap.Windows;

// The child first opens a launcher. Fit the actual game after it creates its window,
// and restore its client area when the display mode or size changes.
public sealed class ChildGameWindow
{
    private Client _game;
    private string _path = "";
    private ChildWindowFit _fit = new();
    private ChildPictureFit _picture = new();
    private long _pictureCapture;

    public long WindowId => _game.Handle;
    public uint ProcessId => _game.ProcessId;
    public long LetterboxedWindow => _picture.Letterboxed ? WindowId : 0;

    internal static bool FillsDesktop(Client client) => client.X == 0 && client.Y == 0 &&
        client.Width == GetSystemMetrics(0) && client.Height == GetSystemMetrics(1);

    public static bool ManualTarget(long window, uint pid) => TryManualTarget(window, pid, out _);

    internal static bool TryManualTarget(long window, uint pid, out Client client)
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        return WindowTarget.TryMeasure((nint)window, out client) &&
            pid != 0 && client.ProcessId == pid && client.Foreground && FillsDesktop(client);
    }

    public bool? Check(string gamePath, Frame? frame, Action<Action> whenIdle, out string dimensions,
        out (string Key, string Detail)? pictureEvent)
    {
        dimensions = "";
        pictureEvent = null;
        using var dpi = new WindowTarget.PhysicalPixels();
        if (_path != gamePath || !WindowTarget.TryMeasure(_game.Handle, out var client) || client.ProcessId != _game.ProcessId)
        {
            _game = default;
            if (string.IsNullOrWhiteSpace(gamePath)) return null;
            var window = WindowTarget.Find(new(ProcessName: Path.GetFileNameWithoutExtension(gamePath)));
            if (!WindowTarget.TryMeasure(window, out client)) return null;
            using var process = GameDevice.OpenProcess(0x1000, false, client.ProcessId);
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            if (process.IsInvalid || !GameDevice.QueryFullProcessImageNameW(process, 0, path, ref size) ||
                !gamePath.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase)) return null;
            _path = gamePath;
            _game = client;
            _fit = new();
            _picture = new();
        }
        var hwnd = client.Handle;
        const int styleIndex = -16;
        uint style = unchecked((uint)GetWindowLongPtrW(hwnd, styleIndex));
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1); // Primary display of this session.
        if (style == 0 || (style & 0x40000000u) != 0 || width <= 0 || height <= 0)
        {
            _picture.NoPicture();
            return null;
        }
        uint borderless = ChildWindowFit.Borderless(style);
        long now = Environment.TickCount64;
        bool stable = _fit.SizeStable(client.Width, client.Height, width, height, now);
        if (!_fit.CanMeasure(client.Width, client.Height))
        {
            _picture.NoPicture();
            return null;
        }
        bool zoomed = IsZoomed(hwnd);
        bool aligned = style == borderless && !zoomed && client.X == 0 && client.Y == 0 &&
            client.Width == width && client.Height == height;
        bool widescreen = Math.Abs(height - width * 9d / 16) <= 1;
        if (aligned && stable && widescreen && frame != null && frame.WindowId == hwnd &&
            frame.Width == width && frame.Height == height)
        {
            if (_pictureCapture != frame.CaptureId) _picture.NoPicture();
            _pictureCapture = frame.CaptureId;
            pictureEvent = CheckPicture(client, frame, now, whenIdle);
        }
        else _picture.NoPicture();

        if (!stable && !aligned) return null;
        var result = _fit.Observe(aligned);
        if (result == WindowFit.Wait) return null;
        if (result is WindowFit.Ready or WindowFit.Exhausted)
        {
            bool fullHd = width == 1920 && height == 1080;
            dimensions = $"desktop={width}x{height} client={client.Width}x{client.Height} origin={client.X},{client.Y} style={style:X8}";
            if (!fullHd) dimensions += " desktopMismatch expected=1920x1080";
            return result == WindowFit.Ready && fullHd;
        }
        if (zoomed) ShowWindowAsync(hwnd, 9); // SW_RESTORE
        else
        {
            if (style != borderless) SetWindowLongPtrW(hwnd, styleIndex, unchecked((nint)borderless));
            SetWindowPos(hwnd, 0, 0, 0, width, height, 0x4034); // Async frame change, no activation or z-order change.
        }
        return null;
    }

    private (string Key, string Detail)? CheckPicture(Client client, Frame frame, long now, Action<Action> whenIdle)
    {
        var content = frame.Content;
        string Detail() => $"{frame.Source} {frame.Width}x{frame.Height} content={content.X},{content.Y}+{content.Width}x{content.Height}" +
            $" bars={(double)(frame.Width - content.Width) / frame.Width:P1}/{(double)(frame.Height - content.Height) / frame.Height:P1}";
        var change = _picture.Observe(frame.Width, frame.Height, content, frame.CapturedMs, now);
        if (change != ChildPictureChange.None)
            return (change switch
            {
                ChildPictureChange.Letterboxed => "game.letterbox",
                ChildPictureChange.Recovered => "game.letterboxRecovered",
                _ => "game.letterboxPersisted"
            }, Detail());
        if (!_picture.CanRefresh(frame.CapturedMs, now)) return null;
        bool? queued = null;
        whenIdle(() =>
        {
            if (!WindowTarget.TryMeasure(client.Handle, out var current) || current != client) return;
            _picture.Refreshing(Environment.TickCount64);
            const uint refreshFrame = 0x4037; // Async frame change, keep size, position, z-order and activation.
            queued = SetWindowPos(client.Handle, 0, 0, 0, 0, 0, refreshFrame);
        });
        return queued.HasValue ? ("game.letterboxRefresh", $"{Detail()} queued={queued.Value}") : null;
    }

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
}
