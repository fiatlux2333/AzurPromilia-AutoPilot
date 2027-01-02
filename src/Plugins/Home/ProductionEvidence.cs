namespace Apap.Plugins.Home;

// Only for a MAX order whose quantity disappeared after the click. Duration is
// evidence of a change, never a quantity estimate or proof of a queued batch.
internal struct ProductionEvidence
{
    private long _frame;
    private int _before, _candidate;

    internal void Reset() => this = default;

    internal void Begin(long frame, int amount, int seconds)
    {
        Reset();
        if (amount <= 0 || seconds <= 0) return;
        _frame = frame;
        _before = seconds;
    }

    internal bool Confirm(long frame, int seconds)
    {
        if (frame < _frame) Reset();
        if (_before == 0 || frame <= _frame) return false;
        _frame = frame;
        if (seconds <= _before || seconds != _candidate)
        {
            _candidate = seconds > _before ? seconds : 0;
            return false;
        }
        Reset();
        return true;
    }
}
