using Apap.Games.AzurPromilia;
using Apap.Plugins.Home;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void BuildingScrollChecks()
    {
        var survey = new HomeBuildings();
        var previous = new HomeIndex();
        Check(survey.NewScanFrame(10) && !survey.NewScanFrame(10), "one observation per captured frame");
        survey.ObservePosition("row.1", 400, 6);
        survey.ObservePosition("row.1", 398, 6);
        survey.ObservePosition("row.1", 260, 6);
        for (int i = 0; i < 8; i++) survey.ObservePosition("row.1", 261, 6);
        Check(survey.ObserveRows(null, false) && !survey.Complete && survey.Save(previous, DateTimeOffset.UnixEpoch) == previous,
            "stalled scrolling ends incomplete without publishing an inventory");
        survey.Clear();
        Check(survey.NewScanFrame(10) && !survey.ObserveRows(null, false), "a fresh scan clears stalled state");

        var scan = DateTimeOffset.UnixEpoch.AddHours(4).AddMinutes(22);
        var title = scan.AddMinutes(198);
        var raw = new HomeIndex(BuildingsChecked: scan, Buildings: [new("furnace", 9, 2), new("furnace", 11, 2),
            new("furnace", 13, 6), new("foundry", 26, 20)]);
        survey.Restore(raw, title);
        var verified = survey.ConfirmSmelters(raw, [("furnace", 9), ("furnace", 13), ("foundry", 26)], title);
        void CoveredScan()
        {
            survey.Clear();
            foreach (string key in new[] { "cell.9", "cell.13", "furnace.11", "foundry.26" }) survey.Add(key, 3);
            survey.ObserveRows("buildingBottom.29", true);
            survey.ObserveRows("buildingBottom.29", true);
        }
        CoveredScan();
        var saved = survey.Save(verified, scan.AddMinutes(361));
        Check(survey.Numbers("furnace").SequenceEqual([9, 13]) && saved.SmeltVerified == title,
            "10:23 scan must retain 07:40 title checks after 04:22 inventory expired");
        CoveredScan();
        var expired = survey.Save(saved, title.AddHours(6));
        Check(survey.Numbers("furnace").SequenceEqual([11]) && expired.SmeltCandidates == null &&
            survey.SmeltProbes([13, 9]).SequenceEqual([9, 11, 13, 26]) && survey.ProbeScroll(13) == 3,
            "expired titles need fresh probes, including hidden scheduled cells");
        var repaired = survey.ConfirmSmelters(expired, [("furnace", 9), ("furnace", 13), ("foundry", 26)], title.AddHours(6));
        survey.Restore(repaired, title.AddHours(6));
        Check(SmeltPlan.Units(survey.Smelters).SequenceEqual([("furnace", 9, 0), ("furnace", 13, 4), ("foundry", 26, 8)]),
            "title recovery removes the false candidate and restores both order offsets");
        CoveredScan();
        var repeated = survey.Save(repaired, repaired.SmeltVerified.AddMinutes(1));
        Check(repeated.SmeltVerified == repaired.SmeltVerified && survey.SmeltProbes([9, 13]).Length == 0 &&
            survey.Numbers("furnace").SequenceEqual([9, 13]),
            "a repeat scan reuses recovered hidden cells without renewing the title verification");
        CoveredScan();
        survey.Add("bench.9", 3);
        Check(survey.SmeltProbes([9, 33]).Length == 0 && !survey.CanConfirm([("furnace", 9)]),
            "an alarm cannot override a different building or invent a row");
    }
}
