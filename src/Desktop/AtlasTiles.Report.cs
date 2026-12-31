using Apap.Games.AzurPromilia;
using OpenCvSharp;

namespace Apap.Desktop;

internal sealed partial class AtlasTiles
{
    private const int ReportEdge = 720, ReportInset = 230, ReportGap = 14;
    private static readonly Scalar ReportBlue = new(255, 120, 20), ReportRed = new(40, 40, 230), ReportPink = new(255, 0, 255);
    private static readonly ImageEncodingParam[] ReportJpegParams = [new(ImwriteFlags.JpegQuality, 86)];

    /// <summary>
    /// The way from the nearest teleport to the find, with a close view of the recognised icon in the emptiest corner.
    /// Only the parts that exist are drawn. Null when there are none.
    /// </summary>
    internal byte[]? FindPicture(GameAssets? assets, WorldPoint at, WorldPoint? teleport, byte[]? shot, (double X, double Y)? icon)
    {
        using var close = shot == null ? null : CloseView(shot, icon);
        var marks = new List<Point>();
        using var map = assets?.MapPath != null ? ReportMap(assets, at, teleport, marks) : null;
        if (map == null) return close?.ToBytes(".jpg", ReportJpegParams);
        if (close != null)
        {
            int far = ReportEdge - ReportGap - ReportInset;
            Point[] corners = [new(ReportGap, ReportGap), new(far, ReportGap), new(ReportGap, far), new(far, far)];
            var corner = corners.MaxBy(c => marks.Min(m => Math.Max(Math.Abs(c.X + ReportInset / 2 - m.X), Math.Abs(c.Y + ReportInset / 2 - m.Y))));
            Cv2.Rectangle(map, new Rect(corner.X - 4, corner.Y - 4, ReportInset + 8, ReportInset + 8), Scalar.White, -1);
            close.CopyTo(map[new Rect(corner.X, corner.Y, ReportInset, ReportInset)]);
        }
        return map.ToBytes(".jpg", ReportJpegParams);
    }

    // Half of the minimap crop around the icon keeps its surroundings and still makes the icon easy to check.
    private static Mat? CloseView(byte[] shot, (double X, double Y)? icon)
    {
        using var photo = Cv2.ImDecode(shot, ImreadModes.Color);
        if (photo.Empty()) return null;
        int side = Math.Min(photo.Width, photo.Height);
        if (icon != null) side /= 2;
        double cx = (icon?.X ?? .5) * photo.Width, cy = (icon?.Y ?? .5) * photo.Height;
        int left = Math.Clamp((int)(cx - side / 2.0), 0, photo.Width - side), top = Math.Clamp((int)(cy - side / 2.0), 0, photo.Height - side);
        using var part = photo[new Rect(left, top, side, side)];
        var view = new Mat();
        Cv2.Resize(part, view, new Size(ReportInset, ReportInset), 0, 0, InterpolationFlags.Cubic);
        if (icon != null)
        {
            double scale = (double)ReportInset / side;
            int half = (int)(photo.Width * .1 * scale);
            Cv2.Rectangle(view, new Rect((int)((cx - left) * scale) - half, (int)((cy - top) * scale) - half, half * 2, half * 2),
                ReportPink, 2, LineTypes.AntiAlias);
        }
        return view;
    }

    private Mat? ReportMap(GameAssets assets, WorldPoint at, WorldPoint? teleport, List<Point> marks)
    {
        var atlas = assets.Atlas;
        var pyramid = Acquire(assets.MapPath!, atlas.Revision);
        if (pyramid == null) return null;
        try
        {
            // Both ends of the way stay in view.
            var centre = teleport is { } node ? Geometry.Lerp(node, at, .5) : at;
            double reach = teleport is { } end ? Math.Max(Math.Abs(end.X - at.X), Math.Abs(end.Y - at.Y)) : 0;
            double span = Math.Max(120 * atlas.UnitsPerMeter, reach * 1.6);
            double step = span / (ReportEdge * atlas.MetersPerPixel);
            var src = pyramid.Levels[Math.Clamp((int)Math.Floor(Math.Log2(Math.Max(1, step))), 0, pyramid.Levels.Length - 1)];
            double sx = src.Width / (double)pyramid.Width, sy = src.Height / (double)pyramid.Height;
            using var transform = new Mat(2, 3, MatType.CV_64FC1, Scalar.All(0));
            transform.Set(0, 0, step * sx);
            transform.Set(1, 1, step * sy);
            transform.Set(0, 2, (centre.X - span / 2) / atlas.MetersPerPixel * sx);
            transform.Set(1, 2, (centre.Y - span / 2) / atlas.MetersPerPixel * sy);
            using var view = new Mat();
            Cv2.WarpAffine(src, view, transform, new Size(ReportEdge, ReportEdge), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap);
            var image = new Mat();
            if (view.Channels() == 4) Cv2.CvtColor(view, image, ColorConversionCodes.BGRA2BGR);
            else view.CopyTo(image);
            Point Spot(WorldPoint p) => new((int)((p.X - centre.X) / span * ReportEdge) + ReportEdge / 2,
                (int)((p.Y - centre.Y) / span * ReportEdge) + ReportEdge / 2);
            var find = Spot(at);
            marks.Add(find);
            if (teleport is { } tp)
            {
                var start = Spot(tp);
                marks.Add(start);
                marks.Add(new((start.X + find.X) / 2, (start.Y + find.Y) / 2));
                DrawWay(image, start, find);
                var box = new Rect(start.X - 22, start.Y - 16, 44, 32);
                Cv2.Rectangle(image, new Rect(box.X - 3, box.Y - 3, box.Width + 6, box.Height + 6), Scalar.White, -1);
                Cv2.Rectangle(image, box, ReportBlue, -1);
                Cv2.PutText(image, "TP", new Point(start.X - 17, start.Y + 9), HersheyFonts.HersheyDuplex, .85, Scalar.White, 2, LineTypes.AntiAlias);
            }
            Cv2.Circle(image, find, 20, Scalar.White, 9, LineTypes.AntiAlias);
            Cv2.Circle(image, find, 20, ReportRed, 5, LineTypes.AntiAlias);
            Cv2.Circle(image, find, 4, ReportRed, -1, LineTypes.AntiAlias);
            return image;
        }
        finally { pyramid.Release(); }
    }

    // The arrow leaves the teleport label and ends at the ring.
    private static void DrawWay(Mat image, Point from, Point to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = double.Hypot(dx, dy);
        if (length < 80) return;
        Point Along(double d) => new((int)(from.X + dx / length * d), (int)(from.Y + dy / length * d));
        Point start = Along(30), end = Along(length - 32);
        foreach (var (ink, width) in new[] { (Scalar.White, 11), (ReportBlue, 5) })
            Cv2.ArrowedLine(image, start, end, ink, width, LineTypes.AntiAlias, 0, Math.Min(.4, 26 / (length - 62)));
    }

    internal static byte[] SamplePicture()
    {
        using var image = new Mat(180, 320, MatType.CV_8UC3, new Scalar(96, 150, 70));
        Cv2.Circle(image, new Point(160, 90), 44, Scalar.White, 8, LineTypes.AntiAlias);
        Cv2.Line(image, new Point(140, 91), new Point(155, 106), Scalar.White, 8, LineTypes.AntiAlias);
        Cv2.Line(image, new Point(155, 106), new Point(182, 75), Scalar.White, 8, LineTypes.AntiAlias);
        return image.ToBytes(".jpg", ReportJpegParams);
    }
}
