using Apap.Games.AzurPromilia;
using Apap.Plugins.Home;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void BuildingScrollChecks()
    {
        var grid = new BuildingGrid();
        Check(grid.Resolve(318) == 0, "alignment alone cannot number an unlabelled list");
        grid.Scroll(2400);
        Check(grid.Resolve(318) == 1, "confirm the aligned top after scrolling up");
        grid.Scroll(-120);
        Check(grid.Resolve(318) == 1, "a missed scroll does not advance building numbers");
        grid.Scroll(-240);
        grid.Track(526);
        grid.Track(426);
        Check(grid.Resolve(354) == 5, "track the first row past the crop without NO labels");
        grid.Scroll(-240);
        grid.Track(270);
        Check(grid.Resolve(494) == 9, "continue through a second fully covered view");
        grid.Scroll(-960);
        Check(grid.Resolve(426) == 0, "cached jumps need fresh row evidence");
        grid.Anchor(29, 734);
        grid.Scroll(-240);
        grid.Track(326);
        Check(grid.Resolve(426) == 25, "a returning bottom row never increments the counter");
        grid.Scroll(-240);
        Check(grid.Resolve(462) == 0, "reject an aliased move after dropped samples");
        grid.Anchor(13, 400);
        grid.Reset();
        Check(grid.Resolve(400) == 0, "a session interruption invalidates the previous anchor");
        for (int digit = 1; digit <= 9; digit++)
            Check(MillView.RetryAmount("", new string((char)('0' + digit), 3), true) == digit, "recognize a repeated quantity glyph");
        Check(new[] { "000", "6", "66", "686", "6666", "191919" }.All(s => MillView.RetryAmount("", s, true) == 0),
            "ambiguous readings must block the duration fallback");
        Check(MillView.RetryAmount("0", "", true) == 0 && MillView.RetryAmount("0", "666", true) == 0 &&
            MillView.RetryAmount("9", "666", true) == 0 && MillView.RetryAmount("19", "18", false) == 0,
            "zero and disagreement are not missing quantities");
        Check(MillView.RetryAmount("", "", true) == null && MillView.RetryAmount("", "19", false) == 19,
            "only a true miss leaves amount absent; a readable multi-digit amount stays usable");

        var survey = new HomeBuildings();
        var previous = new HomeIndex();
        survey.Add("hatch.9", 4);
        Check(survey.Retrace() && survey.Numbers("hatch").Length == 0 && !survey.Retrace() && !survey.Complete,
            "only one unanchored retrace; never combine partial inventories");
        Check(Enumerable.Range(0, 4).All(_ => survey.CanReturnToTop()) && !survey.CanReturnToTop(), "bound missing origin recovery");
        survey.Clear();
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
