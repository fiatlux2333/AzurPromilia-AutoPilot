using Apap.Core;
using Apap.Windows;

namespace Apap.Algorithms;

internal static partial class Program
{
    static class MousePolicyChecks
    {
        public static void Run()
        {
            Check(MousePolicy.ValidTurn(-4096, 4096, 100, 180) && !MousePolicy.ValidTurn(0, 0, 100, 110) &&
                !MousePolicy.ValidTurn(1, 0, 100, 181) && !MousePolicy.ValidTurn(1, 0, 100, 99) &&
                !MousePolicy.ValidTurn(int.MinValue, 1, 100, 110) && !MousePolicy.ValidTurn(0, 4097, 100, 110),
                "manual motion expires and is bounded in both axes");
            bool held = false;
            Check(MousePolicy.FirstPress(ref held, true, true) && !MousePolicy.FirstPress(ref held, true, true) &&
                !MousePolicy.FirstPress(ref held, false, true) && MousePolicy.FirstPress(ref held, true, true),
                "only the first focused F12 down asks to end manual takeover");
            held = false;
            Check(!MousePolicy.FirstPress(ref held, true, false) && !MousePolicy.FirstPress(ref held, true, true) &&
                !MousePolicy.FirstPress(ref held, false, false) && MousePolicy.FirstPress(ref held, true, true),
                "a key held across focus changes cannot recapture the pointer");
            Check(MousePolicy.CanStart(true, false, true, true, false) &&
                !MousePolicy.CanStart(false, false, true, true, false) &&
                !MousePolicy.CanStart(true, true, true, true, false) &&
                !MousePolicy.CanStart(true, false, false, true, false) &&
                !MousePolicy.CanStart(true, false, true, false, false) &&
                !MousePolicy.CanStart(true, false, true, true, true),
                "camera activation requires a live grant, foreground game, focused control and no drag");
            PixelRect client = new(-1320, 25, 1200, 800), content = new(-1320, 88, 1200, 675);
            Check(MousePolicy.ClampToWindow(content, new(-1400, 300)) == new Pixel(-1320, 300) &&
                MousePolicy.ClampToWindow(content, new(50, 900)) == new Pixel(-121, 762) &&
                MousePolicy.ClampToWindow(content, new(-260, 0)) == new Pixel(-260, 88) &&
                MousePolicy.ClampToWindow(content, content.Center) == content.Center,
                "window cursor stays inside the last visible pixel and can slide along an edge");
            PixelRect oversized = new(-1330, 25, 1280, 800);
            Check(MousePolicy.Visible(oversized, client, content, client) == content &&
                MousePolicy.Visible(content, content with { Width = 1199 }, client, client)?.Center == new Pixel(-721, 425),
                "use the visible RDP area even after host layout or one-pixel rounding");
            Check(MousePolicy.Visible(oversized, client, content, new(-1000, 100, 900, 700)) ==
                new PixelRect(-1000, 100, 880, 663) &&
                MousePolicy.Visible(oversized, client, content, new(0, 0, 1024, 768)) == null &&
                MousePolicy.Visible(oversized, client, content with { Height = 1 }, client) == null,
                "the shell, panel and frame all constrain the target and a collapsed intersection cannot capture");
            Check(MousePolicy.RenewDelay(1000, 1000) == 250 && MousePolicy.RenewDelay(1000, 1200) == 50 &&
                MousePolicy.RenewDelay(1000, 1800) == 0,
                "time spent waiting for the host or worker counts toward the next readiness check");
            Check(MousePolicy.Renew(1500, 1080, 1499) == 2080 && MousePolicy.Renew(1500, 1080, 1500) == 0 &&
                MousePolicy.Renew(2300, 1080, 2100) == 0,
                "a late game readiness reply cannot revive a deadline, and the round trip consumes its budget");
        }
    }
}
