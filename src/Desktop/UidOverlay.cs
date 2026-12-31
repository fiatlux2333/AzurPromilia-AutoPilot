using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    internal volatile bool UidOverlayFailed;

    internal PixelRect? UidArea()
    {
        if (!UidMask.Enabled || _cloud != null) return null;
        using var frame = _local.Acquire();
        var id = frame?.WindowId ?? (CodexActive && _local.Status is { WindowId: not 0 } status
            ? status.WindowId : OverlayWindow.ForegroundTarget(_settings.Device));
        if (OverlayWindow.Bounds(id) is not { } client) return null;
        if (frame is { Content.Width: > 0 } && frame.Width == client.Width && frame.Height == client.Height)
            client = frame.Content with { X = client.X + frame.Content.X, Y = client.Y + frame.Content.Y };
        return OverlayRegion.UidBounds(client);
    }
}

internal sealed class UidOverlay(Workbench workspace)
{
    private Window? _window;
    private nint _handle;
    private PixelRect _area;

    internal void Attach(CancellationToken closing)
    {
        var timer = new DispatcherTimer();
        timer.Tick += (_, _) =>
        {
            try
            {
                Update();
                if (!UidMask.Enabled || _window?.IsVisible == true) workspace.UidOverlayFailed = false;
            }
            catch (Exception e)
            {
                if (!workspace.UidOverlayFailed) workspace.NoteFault(e);
                workspace.UidOverlayFailed = true;
                var failed = _window;
                _window = null;
                try { failed?.Close(); }
                catch (Exception closeError) { workspace.NoteFault(closeError); }
            }
            timer.Interval = TimeSpan.FromMilliseconds(workspace.UidOverlayFailed ? 2000 : UidMask.Enabled ? 50 : 400);
        };
        timer.Start();
        closing.Register(() => { timer.Stop(); _window?.Close(); });
    }

    private void Update()
    {
        if (workspace.UidArea() is not { } area)
        {
            if (_window?.IsVisible == true) _window.Hide();
            return;
        }
        if (_window == null)
        {
            _window = new Window
            {
                AllowsTransparency = true, WindowStyle = WindowStyle.None, ShowActivated = false,
                Background = Brushes.Black, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                Topmost = true, Width = 1, Height = 1, Focusable = false, IsHitTestVisible = false
            };
            _handle = new WindowInteropHelper(_window).EnsureHandle();
            OverlayWindow.Prepare(_handle, excludeFromCapture: false);
        }
        if (_window.IsVisible && area == _area) return;
        _area = area;
        Place();
        if (!_window.IsVisible)
        {
            _window.Show();
            Place();
        }

        void Place()
        {
            if (!OverlayWindow.Place(_handle, area, through: true, verifyThrough: true))
                throw new DataError("settings.uidOverlayFailed");
        }
    }
}
