namespace Apap.Games.AzurPromilia.Base;

public static partial class TakeoffTiming
{
    public const int TapMs = 50;
    public const int HoldMs = 500;
    // Key-down to key-down, including 120 ms after release.
    public const int IntervalMs = TapMs + 120;
    public const int TotalMs = 2 * IntervalMs + HoldMs;
}
