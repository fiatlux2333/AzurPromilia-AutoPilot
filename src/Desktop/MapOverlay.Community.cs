using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal sealed partial class MapOverlay
{
    private CommunityLayer[]? _communitySource;
    private AtlasInfo? _communityAtlas;
    private WeakReference<CommunityLayer[]>? _reportedLimit;
    private readonly List<(CommunityLayer Layer, Brush Color)> _community = [];
    private BitmapSource? _communityImage;
    private WorldPoint _communityCenter;
    private int _communityWidth, _communityRange;

    private void ClearCommunity()
    {
        _communitySource = null;
        _communityAtlas = null;
        _community.Clear();
        _communityImage = null;
    }

    // The host publishes a new selection array. Layer IDs are local to each package.
    // Stable kind order paints areas, lines, then pins without merging equal IDs.
    private bool UpdateCommunity(OverlaySample sample, bool suspended)
    {
        var selected = workspace.CommunityLayers;
        if (suspended || selected.Length == 0 || sample.Terrain == null ||
            sample.View is not { Located: true, Dim: false, Player: not null } ||
            sample.Atlas is not { HasImage: true } atlas || atlas.Id != sample.MapId)
        {
            if (_communitySource == null) return false;
            ClearCommunity();
            return true;
        }
        if (ReferenceEquals(selected, _communitySource) && atlas == _communityAtlas) return false;
        ClearCommunity();
        _communitySource = selected;
        _communityAtlas = atlas;
        int pointCount = 0;
        bool limited = false;
        foreach (var layer in selected)
        {
            if (!CommunityDashboard.MatchesAtlas(layer, atlas) || layer.Color is not { Length: 7 } hex || hex[0] != '#' ||
                !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
                continue;
            if (_community.Count >= 128 || pointCount + layer.Points.Length > 8192)
            {
                limited = true;
                continue;
            }
            pointCount += layer.Points.Length;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            _community.Add((layer, brush));
        }
        if (limited && (_reportedLimit == null || !_reportedLimit.TryGetTarget(out var reported) ||
            !ReferenceEquals(reported, selected)))
        {
            _reportedLimit = new(selected);
            workspace.NoteFault(new DataError("community.layerLimit"), "community");
        }
        return true;
    }

    // Rasterize only the annotations, with room to pan in any direction.
    private void DrawCommunity(DrawingContext dc, WorldPoint center, int width, int range)
    {
        if (_community.Count == 0) return;
        try { DrawCommunityImage(dc, center, width, range); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep the built-in overlay running. Retry only after selection or atlas changes.
            _community.Clear();
            _communityImage = null;
            workspace.NoteFault(error, "community");
        }
    }

    private void DrawCommunityImage(DrawingContext dc, WorldPoint center, int width, int range)
    {
        int margin = width / 4, edge = width + 2 * margin;
        double scale = (double)width / range;
        double dx = (_communityCenter.X - center.X) * scale, dy = (_communityCenter.Y - center.Y) * scale;
        if (_communityImage == null || width != _communityWidth || range != _communityRange ||
            Math.Max(Math.Abs(dx), Math.Abs(dy)) > margin - 1)
        {
            var visual = new DrawingVisual();
            using (var ctx = visual.RenderOpen())
            {
                var labels = new List<(Point At, int Number, Pen Border)>(64);
                var marginLabels = new List<(Point At, int Number, Pen Border)>();
                var viewport = new Rect(margin, margin, width, width);
                foreach (var (layer, color) in _community.OrderBy(item => item.Layer.Kind, StringComparer.Ordinal))
                    DrawLayer(ctx, layer, color, center, edge, scale, viewport, labels, marginLabels);

                // Reserve the label budget for the current viewport before filling the pan margin.
                foreach (var candidate in marginLabels)
                {
                    if (CanLabel(labels, candidate.At)) labels.Add(candidate);
                    else ctx.DrawEllipse(candidate.Border.Brush, null, candidate.At, 2.5, 2.5);
                }

                // Draw labels last so dense fallback dots cannot obscure the numbers.
                foreach (var (p, number, pen) in labels)
                {
                    var label = Text(number.ToString(CultureInfo.InvariantCulture), 11, Brushes.White);
                    double radius = Math.Max(10, label.Width / 2 + 3);
                    ctx.DrawRoundedRectangle(Ink, pen, new Rect(p.X - radius, p.Y - 10, radius * 2, 20), 10, 10);
                    ctx.DrawText(label, new Point(p.X - label.Width / 2, p.Y - label.Height / 2));
                }
            }
            var image = new RenderTargetBitmap(edge, edge, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            image.Freeze();
            _communityImage = image;
            _communityCenter = center;
            _communityWidth = width;
            _communityRange = range;
            dx = dy = 0;
        }
        dc.DrawImage(_communityImage, new Rect(dx - margin, dy - margin, edge, edge));
    }

    private static bool CanLabel(List<(Point At, int Number, Pen Border)> labels, Point p)
    {
        if (labels.Count >= 64) return false;
        foreach (var label in labels)
            if (Math.Abs(label.At.X - p.X) < 40 && Math.Abs(label.At.Y - p.Y) < 26) return false;
        return true;
    }

    private static void DrawLayer(DrawingContext dc, CommunityLayer layer, Brush color, WorldPoint center,
        int edge, double scale, Rect viewport, List<(Point At, int Number, Pen Border)> labels,
        List<(Point At, int Number, Pen Border)> marginLabels)
    {
        Point Project(double[] p) => new(edge / 2d + (p[0] - center.X) * scale, edge / 2d + (p[1] - center.Y) * scale);
        var points = layer.Points;
        var pen = new Pen(color, 2) { LineJoin = PenLineJoin.Round };
        var bounds = new Rect(-20, -20, edge + 40, edge + 40);
        if (layer.Kind == "pins")
        {
            for (int i = 0; i < points.Length; i++)
            {
                var p = Project(points[i]);
                if (!bounds.Contains(p)) continue;
                var candidates = viewport.Contains(p) ? labels : marginLabels;
                if (labels.Count < 64 && p.X >= 0 && p.X <= edge && p.Y >= 0 && p.Y <= edge &&
                    CanLabel(candidates, p))
                    candidates.Add((p, i + 1, pen));
                else
                    dc.DrawEllipse(color, null, p, 2.5, 2.5);
            }
            return;
        }

        // Each line starts a separate figure. Only area boundaries close.
        bool area = layer.Kind == "area";
        var path = new StreamGeometry();
        var arrows = new StreamGeometry();
        using (var stroke = path.Open())
        using (var tips = arrows.Open())
        {
            var a = Project(points[0]);
            stroke.BeginFigure(a, area, area);
            double next = 0;
            for (int i = 1; i < points.Length; i++)
            {
                var b = Project(points[i]);
                stroke.LineTo(b, true, true);
                if (!area) AddDirections(tips, a, b, bounds, ref next);
                a = b;
            }
        }
        if (area)
        {
            dc.PushOpacity(.2);
            dc.DrawGeometry(color, null, path);
            dc.Pop();
        }
        dc.DrawGeometry(null, Shadow, path);
        dc.DrawGeometry(null, pen, path);
        if (!area) dc.DrawGeometry(color, new Pen(Ink, 1), arrows);
    }

    private static void AddDirections(StreamGeometryContext tips, Point a, Point b, Rect bounds, ref double next)
    {
        var delta = b - a;
        double length = delta.Length;
        if (length == 0) return;
        var direction = delta / length;
        var wing = new Vector(-direction.Y, direction.X) * 5;
        // Keep spacing across short segments and skip the offscreen part of long segments.
        if (next == 0) next = Math.Min(32, length / 2);
        var toCenter = new Point(bounds.Width / 2 + bounds.X, bounds.Height / 2 + bounds.Y) - a;
        double along = Vector.Multiply(toCenter, direction);
        double start = next + Math.Max(0, Math.Ceiling((along - bounds.Width - next) / 64)) * 64;
        for (double d = start; d <= Math.Min(length, along + bounds.Width); d += 64)
        {
            var p = a + direction * d;
            if (!bounds.Contains(p)) continue;
            tips.BeginFigure(p + direction * 6, true, true);
            tips.LineTo(p - direction * 5 + wing, true, false);
            tips.LineTo(p - direction * 5 - wing, true, false);
        }
        if (next <= length) next += (Math.Floor((length - next) / 64) + 1) * 64;
        next -= length;
    }
}
