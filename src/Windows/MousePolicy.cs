using Apap.Core;

namespace Apap.Windows;

public static class MousePolicy
{
    public const int TurnLimitMs = 80;
    public static string TurnEvent(Guid lease) => $@"Global\Apap.Turn.{lease:N}";

    public static bool ValidTurn(int dx, int dy, long sampled, long now) =>
        (dx != 0 || dy != 0) && dx is >= -4096 and <= 4096 && dy is >= -4096 and <= 4096 &&
        sampled >= 0 && now - sampled is >= 0 and <= TurnLimitMs;

    internal static bool ReleasePressed(ref bool held, bool down, bool foreground)
    {
        bool release = foreground && down && !held;
        held = down;
        return release;
    }

    internal static bool CanStart(bool ready, bool expired, bool foreground, bool focused, bool buttonDown) =>
        ready && !expired && foreground && focused && !buttonDown;

    internal static PixelRect? Visible(PixelRect control, PixelRect panel, PixelRect frame, PixelRect shell)
    {
        PixelRect visible = control.Intersect(panel).Intersect(frame).Intersect(shell);
        return visible.Width > 1 && visible.Height > 1 ? visible : null;
    }

    internal static int RenewDelay(long sent, long now) => (int)Math.Max(0, sent + 250 - now);

    internal static long Renew(long previousDeadline, long sent, long now) =>
        now < previousDeadline && now - sent is >= 0 and < 1000 ? sent + 1000 : 0;
}
