namespace Apap.Games.AzurPromilia.Base;

// The frame clock, not the number of control-loop ticks, establishes a second ground observation.
internal static class LaunchWindow
{
    // A grounded rider just outside a mid-route stop can walk back. Never initiate
    // a walk while a launch is in flight, or trust a distant fix as a local offset.
    internal static bool CanWalkBack(double remaining, double radius, bool onFoot, long launchedAt) =>
        onFoot && launchedAt == 0 && remaining > radius && remaining <= radius + 2;

    internal const int VerifyMs = 3500, RetryUntilMs = 4700;
    internal static bool Open(int attempt, long now, long launch) =>
        attempt == 1 && now - launch is >= VerifyMs and < RetryUntilMs;

    internal static bool CanSample(int attempt, long now, long captured, long launch, bool onFoot) =>
        onFoot && Open(attempt, now, launch) &&
        captured >= launch + VerifyMs && now - captured is >= 0 and <= 500;
}
