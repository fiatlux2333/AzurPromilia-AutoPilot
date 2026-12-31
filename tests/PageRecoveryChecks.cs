using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckPageRecovery()
    {
        var recovery = new PageRecovery();
        recovery.Begin(100, 7);
        Check(recovery.Waiting(300, 7), "duplicate capture after loss");
        Check(!recovery.Waiting(350, 8), "fresh frame resumes observation");
        recovery.Begin(500, 9);
        Check(!recovery.Waiting(1700, 9), "static window cannot hang recovery");
        Check(!recovery.WaitForBoss(0, false, true, 10) && !recovery.WaitForBoss(0, true, true, 80), "only near boss");
        Check(recovery.WaitForBoss(100, true, true, 10) && recovery.WaitForBoss(30099, true, true, null), "boss intro survives lost pose");
        Check(!recovery.WaitForBoss(30100, true, true, 10), "boss intro deadline cannot slide");
        Check(!recovery.WaitForBoss(30200, true, false, 10) && recovery.WaitForBoss(30300, true, true, 10), "HUD resumes immediately");
        recovery.Reset();
        Check(!recovery.WaitForBoss(30400, true, true, null), "reset clears intro wait");
        recovery.BeginBlock("ap.unknown", 40000);
        recovery.LastBlackAt = 40100;
        recovery.ExcludeInputWait(10000);
        Check(!recovery.BeginBlock("ap.unknown", 54999) && 54999 - recovery.BlockedAt == 4999,
            "input outage cannot consume the unknown-page grace period");
        recovery.EscapeStep = 2;
        Check(!recovery.BeginBlock("ap.unknown", 55000) && recovery.BlockedAt == 50000 && recovery.EscapeStep == 2,
            "continuous obstruction keeps its original timeout and next step");
        recovery.ExcludeInputWait(2000);
        recovery.ExcludeInputWait(3000);
        Check(!recovery.BeginBlock("ap.unknown", 60000) && 60000 - recovery.BlockedAt == 5000 &&
            recovery.LastBlackAt == 55100 && recovery.EscapeStep == 2, "resync pauses timers without replaying actions");
        Check(recovery.BeginBlock("ap.reconnect", 61000) && recovery.LastBlackAt == 0 && recovery.EscapeStep == 0,
            "a different obstruction starts a new budget");
        recovery.EscapeStep = 4;
        recovery.ExcludeInputWait(2500);
        Check(!recovery.BeginBlock("ap.reconnect", 63500) && recovery.EscapeStep == 4, "resync cannot renew reconnect attempts");
        recovery.Reset();
        Check(recovery.BeginBlock("ap.reconnect", 70000) && recovery.BlockedAt == 70000 && recovery.EscapeStep == 0,
            "full session reset starts a new budget even for the same page");
        var pixels = new byte[1280 * 180];
        Array.Fill(pixels, (byte)255, 175 * 1280, 5 * 1280);
        Check(PageRecovery.Black(pixels, 1280, new(0, 0, 320, 180)), "black transition with bottom HUD");
        Array.Fill(pixels, (byte)64, 80 * 1280, 20 * 1280);
        Check(!PageRecovery.Black(pixels, 1280, new(0, 0, 320, 180)), "visible page content");
    }

    private static void CheckHomePageWaits()
    {
        Check(HomeSchedule.WaitForNest("ap.unknown", null, false, false), "wait through nest opening frame");
        Check(HomeSchedule.WaitForNest("ap.buildings", null, true, false), "do not interrupt nest loading");
        Check(!HomeSchedule.WaitForNest("ap.hatch", null, false, false), "resume when nest settles");
        Check(!HomeSchedule.WaitForNest("ap.unknown", "ap.cost", false, false), "preserve card prompt check");
        Check(!HomeSchedule.WaitForNest("ap.unknown", "ap.blocker", false, true), "process confirmed hatch result");
        Check(HomeSchedule.WaitForNest("ap.hatch", "ap.settlement", false, false) &&
            !HomeSchedule.WaitForNest("ap.hatch", "ap.settlement", false, true), "nest settlement needs confirmed result");
        Check(!HomeSchedule.WaitForNest("ap.loading", "ap.cost", true, false), "loading must not hide a protected prompt");
        Check(HomeSchedule.WaitForProduction("ap.unknown", null, false), "retry a missed mill frame after submitting");
        Check(HomeSchedule.WaitForProduction("ap.mill", "ap.blocker", false), "wait through temporary mill obstruction");
        Check(!HomeSchedule.WaitForProduction("ap.mill", null, false), "resume verification on clear mill frame");
        Check(!HomeSchedule.WaitForProduction("ap.unknown", "ap.settlement", true), "process expected collection reward");
        Check(!HomeSchedule.WaitForProduction("ap.unknown", "ap.cost", false), "preserve protected prompt handling");
    }
}
