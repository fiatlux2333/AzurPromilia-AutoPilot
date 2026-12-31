namespace Apap.Plugins.Home;

internal sealed class QueueTime
{
    private const int FallbackSeconds = 300;
    // Only confirmed submissions have known waiting durations. Older batches precede them.
    private readonly Queue<int> _submitted = new(4);
    public bool NeedsReading { get; private set; } = true;
    public DateTimeOffset End { get; private set; }
    public bool Estimated { get; private set; }

    public void Observe(int free, int seconds, DateTimeOffset now)
    {
        int occupied = 4 - free;
        // Retry a missing clock only on an already scheduled inspection, without delaying production.
        NeedsReading = occupied > 0 && seconds == 0;
        // The first remaining slot now has its own clock. Keep only the waiting tail.
        while (_submitted.Count > Math.Max(0, occupied - 1)) _submitted.Dequeue();
        if (occupied == 0)
        {
            End = default;
            Estimated = false;
            return;
        }
        int unmeasured = occupied - _submitted.Count;
        Estimated = unmeasured > 1 || seconds == 0;
        if (seconds == 0 && End > now) return;
        End = now.AddSeconds(seconds == 0 ? FallbackSeconds : seconds * unmeasured);
        foreach (int duration in _submitted) Append(duration);
    }

    public void Collected() => NeedsReading = true;

    public void Add(int seconds, DateTimeOffset now)
    {
        _submitted.Enqueue(seconds);
        if (End < now) End = now;
        Append(seconds);
    }

    private void Append(int seconds)
    {
        Estimated |= seconds == 0;
        End = End.AddSeconds(seconds == 0 ? FallbackSeconds : seconds);
    }
}
