using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record NearTeleport(string Label, WorldPoint At, int Compass, int Meters)
{
    /// <summary>Compass is 0 for north and counts clockwise in steps of 45 degrees. Map Y grows to the south.</summary>
    public static NearTeleport? Find(IEnumerable<(string Label, WorldPoint At)> nodes, WorldPoint point, double unitsPerMeter)
    {
        var all = nodes.ToArray();
        if (all.Length == 0) return null;
        var (label, at) = all.MinBy(n => n.At.DistanceTo(point));
        double angle = Math.Atan2(point.X - at.X, at.Y - point.Y) * 4 / Math.PI;
        return new(label, at, ((int)Math.Round(angle) + 8) % 8, (int)Math.Round(at.DistanceTo(point) / unitsPerMeter));
    }
}
