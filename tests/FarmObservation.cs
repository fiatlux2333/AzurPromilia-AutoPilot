using Apap.Games.AzurPromilia.Farm;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckFarmObservation()
    {
        var gap = new CombatGap();
        Check(gap.Decide(95000, true, true) == CombatDecision.SkipLine &&
            gap.Decide(95000, true, false) == CombatDecision.Review &&
            gap.Decide(94999, false, true) == CombatDecision.Continue,
            "only a timed-out fight with a visible world can advance automatically");
        gap.Expired(100);
        gap.FocusDelay(1100, true);
        gap.FocusDelay(90000, true);
        Check(gap.Decide(100000, true, false) == CombatDecision.Continue,
            "a background window never turns a fight into a skipped line or a review");
        Check(gap.FocusDelay(101100, false) == 100000 && gap.FocusDelay(101200, false) == 0 &&
            gap.MissingMs(101200) == 1100 && !gap.Expired(106099) && gap.Expired(106100),
            "foreground wait is excluded once without forgiving the earlier HUD loss");
        Check(gap.Decide(106100, true, true) == CombatDecision.Review,
            "lost combat observations take precedence over the line timeout");
        gap.FocusDelay(106200, true);
        gap.Restart();
        Check(gap.FocusDelay(120000, false) == 0, "a new fight never inherits the previous focus wait");
        Check(!gap.Expired(100) && !gap.Expired(1874) && gap.Reset(3000) == 2900,
            "a 1774 ms cinematic must not exhaust the combat observation budget");
        Check(!gap.Active && !gap.Expired(8000) && !gap.Expired(13999) && gap.Expired(14000),
            "a continuous six-second loss requires review");
        gap.Restart();
        Check(!gap.Expired(90000) && gap.MissingMs(90000) == 0, "resume starts a fresh observation window");
        for (int i = 0; i < 3; i++)
        {
            long start = 90000 + i * 6000;
            Check(!gap.Expired(start) && !gap.Expired(start + 5000) && gap.Reset(start + 5000) == 5000,
                "normal animations credit only the current missing interval");
        }
        Check(!gap.Expired(108000) && !gap.Expired(112999) && gap.Expired(113000),
            "short HUD recoveries cannot extend combat indefinitely");
        gap.Restart();
        Check(!gap.Active && gap.MissingMs(200000) == 0, "a new encounter does not inherit previous losses");
    }
}
