using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public static class UidMask
{
    // Each desktop or child process hosts one active client profile.
    public static volatile bool Enabled;

    // Only paint independent output buffers. The shared recognition frame is read-only.
    public static void Paint(Mat output, PixelRect content, bool required = false)
    {
        if (!required && !Enabled) return;
        var area = OverlayRegion.UidBounds(content).Intersect(new(0, 0, output.Width, output.Height));
        if (area.Width == 0 || area.Height == 0) return;
        using var region = new Mat(output, new Rect(area.X, area.Y, area.Width, area.Height));
        region.SetTo(Scalar.All(0));
    }
}
