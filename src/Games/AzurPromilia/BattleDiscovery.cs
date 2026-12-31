using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed record FarmFind(long Id, string Map, string Action, string Evidence);

public sealed partial class GameSession
{
    // Only fire on committed battle discoveries, never survey previews or replays.
    public Action<FarmFind>? OnFarmFind { get; init; }

    private void RecordBattleFind(Frame frame, Scene scene, PixelRect mini, IconHit? pin,
        SpecialHit hit, RunContext run, CancellationToken cancel)
    {
        var special = pin ?? new IconHit(DiscoveryVision.Special, hit.OffsetX, hit.OffsetY, hit.Confidence, true);
        ClearBossEvidence();
        SpecialSeen = true;
        run.Release();
        run.Status("farm.special");
        run.Log.Add("farm.special", $"proof={hit.Evidence} score={hit.Confidence:F4} frame={frame.Sequence}");
        WorldPoint? position = null;
        try
        {
            var fix = Locator?.LocateMini(frame, scene, run.Live.Pose, false, cancel);
            if (fix is { Position: { } here, Ambiguous: false, Score: >= .43 } && IsCurrent(frame))
            {
                position = here;
                run.Measure(here, fix.Score);
            }
        }
        catch (Exception ex) when (ex is OpenCvSharp.OpenCVException or ArgumentException or IOException)
        { run.Log.Add("discovery.failed", ex.GetType().Name); }
        if (Scanner != null) Farming.Found(Scanner.Encounter(frame, mini, special, position, run,
            hit.Channel == "farmShiny.hit.screen" ? "screen" : "minimap", OnFarmFind));
    }
}
