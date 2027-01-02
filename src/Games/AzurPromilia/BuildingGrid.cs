namespace Apap.Games.AzurPromilia;

// Coordinates are in the 1080p layout. A wheel command never advances the row number.
internal sealed class BuildingGrid
{
    internal const int Pitch = 308;
    private int? _origin;
    private int _start;
    private bool _returning;
    private bool _aligned;
    internal bool Tracking { get; private set; }

    internal void Reset()
    {
        _origin = null;
        _returning = _aligned = Tracking = false;
    }

    internal void Scroll(int delta)
    {
        _returning = delta > 0;
        Tracking = delta is -120 or -240 && _origin.HasValue;
        _start = _origin.GetValueOrDefault();
        if (!Tracking) _origin = null; // A cached jump needs a new absolute reference.
    }

    internal void Track(int center)
    {
        if (!Tracking || _origin is not int origin) return;
        int rows = (int)Math.Round((center - origin) / (double)Pitch);
        int next = center - rows * Pitch;
        // Large gaps between samples can alias neighbouring rows. Re-anchor instead of guessing.
        _origin = Math.Abs(next - origin) <= 140 && next <= _start + 14 ? next : null;
    }

    internal void Anchor(int first, int center)
    {
        _origin = center - (first - 1) / 4 * Pitch;
        _returning = _aligned = Tracking = false;
    }

    internal int Resolve(int center)
    {
        Track(center);
        bool top = Math.Abs(center - 318) <= 14;
        if (_returning && _aligned && top) _origin = center;
        _aligned = top;
        _returning = Tracking = false;
        if (_origin is not int origin) return 0;
        int rows = (int)Math.Round((center - origin) / (double)Pitch);
        return rows is >= 0 and < 100 && Math.Abs(center - origin - rows * Pitch) <= 14 ? 1 + 4 * rows : 0;
    }
}
