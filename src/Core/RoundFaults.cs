namespace Apap.Core;

internal enum FaultAction { Interrupted, Retry, TrySkipLine, Fail }

// Counts consecutive exceptions within an attempt, not skipped lines across rounds.
internal struct RoundFaults
{
    private int _count;
    private bool _outsideActivity;

    public void Clear() => this = default;

    public FaultAction Record(bool inActivity, bool interrupted)
    {
        if (interrupted) return FaultAction.Interrupted;
        _outsideActivity |= !inActivity;
        if (++_count < 3) return FaultAction.Retry;
        return _outsideActivity ? FaultAction.Fail : FaultAction.TrySkipLine;
    }
}
