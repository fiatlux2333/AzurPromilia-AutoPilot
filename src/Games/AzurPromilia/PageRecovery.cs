using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal sealed class PageRecovery
{
    private long? _firstSequence;
    private long _until;

    private long? _bossUntil;

    public string? Block { get; private set; }
    public long BlockedAt { get; private set; }
    public long LastBlackAt { get; set; }
    public int EscapeStep { get; set; }

    public void Reset()
    {
        (_firstSequence, _until, _bossUntil) = (null, 0, null);
        ClearBlock();
    }

    public void ClearBlock() => (Block, BlockedAt, LastBlackAt, EscapeStep) = (null, 0, 0, 0);

    // Input recovery is not a new page. Pause the clocks without replenishing any action budget.
    public void ExcludeInputWait(long elapsed)
    {
        if (Block == null || elapsed <= 0) return;
        BlockedAt += elapsed;
        if (LastBlackAt != 0) LastBlackAt += elapsed;
    }

    public bool BeginBlock(string top, long now)
    {
        if (Block == top) return false;
        (Block, BlockedAt, LastBlackAt, EscapeStep) = (top, now, 0, 0);
        return true;
    }

    // Interrupt clears the pose. Keep the original deadline across black and unknown frames.
    public bool WaitForBoss(long now, bool approaching, bool hidden, double? distance)
    {
        if (!approaching || !hidden) _bossUntil = null;
        else if (_bossUntil == null && distance is <= 35) _bossUntil = now + 30000;
        return now < _bossUntil;
    }

    public void Begin(long now, long sequence)
    {
        _firstSequence = sequence;
        _until = now + 1200;
    }

    public bool Waiting(long now, long sequence)
    {
        if (_firstSequence == null) return false;
        // A static window may not produce a second frame.
        if (now < _until && sequence == _firstSequence) return true;
        _firstSequence = null;
        return false;
    }

    // Only inspect an unclassified page. Ignore the edge HUD (latency and UID).
    public static bool Black(Frame frame)
    {
        var r = frame.Content.Intersect(new(0, 0, frame.Width, frame.Height));
        return Black(frame.Pixels, frame.Stride, r);
    }

    internal static bool Black(ReadOnlySpan<byte> p, int stride, PixelRect r)
    {
        if (r.Width < 32 || r.Height < 18) return false;
        int bright = 0;
        for (int y = 1; y < 18; y++)
        for (int x = 1; x < 32; x++)
        {
            int i = (r.Y + y * r.Height / 18) * stride + (r.X + x * r.Width / 32) * 4;
            if ((p[i] > 16 || p[i + 1] > 16 || p[i + 2] > 16) && ++bright > 5) return false;
        }
        return true;
    }
}
