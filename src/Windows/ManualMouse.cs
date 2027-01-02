using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;
using static Apap.Windows.WindowTarget;

namespace Apap.Windows;

public sealed record MouseStatus(bool Captured, string? Reason = null, bool WindowCursor = false);

// One RDP takeover owns one hook thread and one game readiness observer.
public sealed partial class ManualMouse : IDisposable
{
    const int F9 = 0x78, F12 = 0x7B;
    volatile bool _windowCursor;
    bool _switchPending;
    bool Active => _relaying || _windowCursor;
    readonly Lock _gate = new();
    nint _window, _root;
    int _generation;
    bool _disposed;
    PixelRect _client;

    // Revoke pending turns even if the worker has already opened the event.
    // Every caller holds _gate.
    void Release()
    {
        _generation++;
        _switchPending = false;
        _windowCursor = false;
        _relaying = false;
        _turnStop?.Set();
        _turnStop?.Dispose();
        _turnStop = null;
        _turnPending = false;
        _dx = _dy = 0;
        _reason = null;
        AppDomain.CurrentDomain.ProcessExit -= Exiting;
    }

    void Exiting(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _handBack = null;
            Release();
        }
    }

    bool Foreground() => _root != 0 && _root == GetForegroundWindow() && GetAncestor(_window, 2) == _root &&
        IsOriginal(_root, (uint)Environment.ProcessId) && IsWindowVisible(_window) &&
        IsWindowEnabled(_window) && IsWindowEnabled(_root);

    bool Focused(bool includeRoot = false)
    {
        var info = new ThreadInfo { Size = Marshal.SizeOf<ThreadInfo>() };
        return GetGUIThreadInfo(0, ref info) && (info.Focus == _window || IsChild(_window, info.Focus) ||
            includeRoot && info.Focus == _root);
    }

    static bool TryBounds(nint window, out PixelRect bounds)
    {
        using var dpi = new PhysicalPixels();
        bounds = default;
        Point p = default;
        if (!GetClientRect(window, out var r) || !ClientToScreen(window, ref p)) return false;
        bounds = new(p.X, p.Y, r.Right, r.Bottom);
        return r.Right > 1 && r.Bottom > 1;
    }

    bool TryArea(out PixelRect area)
    {
        if (!TryBounds(_window, out area)) return false;
        // ChildView embeds the RDP control in a borrowed panel inside a local
        // frame. A WinForms layout pass can resize the control independently.
        nint panel = GetAncestor(_window, 1), frame = GetAncestor(panel, 1);
        if (GetAncestor(frame, 1) != _root || !TryBounds(panel, out var panelArea) ||
            !TryBounds(frame, out var frameArea) || !TryBounds(_root, out var shellArea) ||
            MousePolicy.Visible(area, panelArea, frameArea, shellArea) is not { } visible) return false;
        area = visible;
        return true;
    }

    static PixelRect Desktop() => new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    bool ButtonDown() => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 ||
        GetAsyncKeyState(4) < 0 || GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0;

    bool Hit(Point point, PixelRect area) =>
        area.Contains(new(point.X, point.Y)) && WindowFromPoint(point) is var hit &&
        (hit == _window || IsChild(_window, hit));

    static bool GetClipCursor(out PixelRect rect)
    {
        bool ok = ReadClip(out var r);
        rect = new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return ok;
    }

    void Watch()
    {
        bool swallow = false, held = false, swallowSwitch = false, switchHeld = false;
        nint Keyboard(int code, nuint message, nint data)
        {
            int key = code == 0 ? Marshal.ReadInt32(data) : 0;
            if (key is F9 or F12 &&
                (Marshal.ReadInt32(data, 8) & 0x10) == 0)
            {
                bool down = message is 0x100 or 0x104;
                lock (_gate)
                {
                    bool foreground = !_disposed && Foreground();
                    // The dashboard handles its own editable fields and dialogs.
                    bool handle = foreground && Focused(true)
                        && GetAsyncKeyState(0x10) >= 0 && GetAsyncKeyState(0x11) >= 0 && GetAsyncKeyState(0x12) >= 0
                        && GetAsyncKeyState(0x5B) >= 0 && GetAsyncKeyState(0x5C) >= 0;
                    ref bool pressed = ref (key == F9 ? ref switchHeld : ref held);
                    ref bool consumed = ref (key == F9 ? ref swallowSwitch : ref swallow);
                    if (MousePolicy.FirstPress(ref pressed, down, handle && (key == F12 || Active)))
                    {
                        consumed = true;
                        if (key == F12) HandBack();
                        else if (!ButtonDown()) _switchPending = !_switchPending;
                    }
                    // Do not swallow a key-up whose down went to the dashboard.
                    if (GetForegroundWindow() != _root) consumed = false;
                    if (consumed) { consumed = down; return 1; }
                    if (key == F12 && handle && down) return 1;
                }
            }
            return CallNextHookEx(0, code, message, data);
        }

        Hook keyboard = Keyboard, mouse = Mouse;
        nint keyHook = 0, mouseHook = 0;
        try
        {
            using var dpi = new PhysicalPixels();
            nint module = GetModuleHandleW(null);
            held = GetAsyncKeyState(F12) < 0;
            switchHeld = GetAsyncKeyState(F9) < 0;
            keyHook = SetWindowsHookExW(13, keyboard, module, 0);
            if (keyHook == 0) throw new System.ComponentModel.Win32Exception();
            mouseHook = SetWindowsHookExW(14, mouse, module, 0);
            if (mouseHook == 0) throw new System.ComponentModel.Win32Exception();
            _ = Task.Run(ObserveGame);
            while (true)
            {
                if (MsgWaitForMultipleObjectsEx(0, 0, 16, 0x04FF, 4) == uint.MaxValue)
                    throw new System.ComponentModel.Win32Exception();
                PeekMessageW(out _, 0, 0, 0, 1);
                lock (_gate)
                {
                    if (_disposed)
                    {
                        if ((swallow || swallowSwitch) && GetForegroundWindow() == _root && IsOriginal(_root, (uint)Environment.ProcessId))
                            continue;
                        return;
                    }
                    if (!Active) continue;
                    if (!Foreground() || !Focused() || !TryArea(out var current) ||
                        current != _client || Environment.TickCount64 >= _until) HandBack();
                    else if (_switchPending && _until - Environment.TickCount64 > 500 && !ButtonDown())
                    {
                        bool toWindow = !_windowCursor;
                        Release();
                        StartMode(_until, toWindow);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Manual mouse: {0}", ex.GetType().Name);
            lock (_gate) if (!_disposed) FailedAttempt("mouse.hook");
        }
        finally
        {
            if (mouseHook != 0) UnhookWindowsHookEx(mouseHook);
            if (keyHook != 0) UnhookWindowsHookEx(keyHook);
            GC.KeepAlive(mouse);
            GC.KeepAlive(keyboard);
        }
    }

    delegate nint Hook(int code, nuint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, Menu, Move, Caret;
        public Rect CaretRect;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint id, ref ThreadInfo info);
    [DllImport("user32")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32")] static extern nint GetAncestor(nint hwnd, int flags);
    [DllImport("user32")] static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32")] static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("user32", EntryPoint = "GetClipCursor")] static extern bool ReadClip(out Rect rect);
    [DllImport("user32")] static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32", SetLastError = true)] static extern nint SetWindowsHookExW(int id, Hook callback, nint module, uint thread);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern bool PeekMessageW(out Message message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32")] static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint mask, uint flags);
}
