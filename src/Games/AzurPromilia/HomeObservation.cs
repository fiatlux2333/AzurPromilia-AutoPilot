using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    private bool _watchRow;
    public bool BuildingRowMoved { get; private set; }
    public long ReceiptFrame { get; private set; } = -1;
    private readonly OverlayStillness _arrival = new();

    // Read only: a failed step may have timed out before observing the current frame.
    public async ValueTask<bool> CanResumeHomeAsync(Frame? frame, RunContext run, CancellationToken token)
    {
        if (frame == null || !IsCurrent(frame) || frame.Sequence <= run.LastCommandFrame) return false;
        var scene = await _vision.ObserveAsync(frame, null, "ap.buildings", token).ConfigureAwait(false);
        return IsCurrent(frame) && scene.Overlay == null && !scene.Hits.ContainsKey("danger") &&
            (scene.Page is "ap.buildings" or "ap.home" or "ap.menu" || scene is { Page: "ap.world", MiniMap: not null });
    }

    private void WatchBuildingRow(Scene scene, InputAction action)
    {
        if (scene.Page == "ap.buildings" && action.Kind == InputKind.Scroll) _vision.Buildings.Scroll(action.Value);
        else _vision.Buildings.Reset();
        BuildingRowMoved = false;
        _watchRow = action is { Kind: InputKind.Scroll, Value: < 0 } && scene.Page == "ap.buildings" &&
            scene.Hits.Keys.Any(k => k.StartsWith("buildingBottom.", StringComparison.Ordinal));
    }

    // The list springs back before settled OCR. Sample just the first cell while waiting.
    private void ObserveBuildingRow(Frame frame)
    {
        if (frame.Sequence <= _afterFrame || ScreenAnalysis.BuildingBase(frame, 0, 749) ||
            !ScreenAnalysis.BuildingBase(frame, 0, 649)) return;
        BuildingRowMoved = true;
        _watchRow = false;
    }

    // Small price and quantity labels need the bundled reader even with system OCR selected.
    private ValueTask<IReadOnlyList<TextHit>> ReadSeedText(Frame frame, PixelRect area, string locale, CancellationToken token)
    {
        if (Settings.OcrEngine == "windows" && RecheckText(frame, area, token) is { Count: > 0 } local)
            return ValueTask.FromResult(local);
        return ReadHudText(frame, area, locale, token);
    }

    public ValueTask<Dictionary<string, PixelRect>> SeedStoreAsync(Frame frame, CancellationToken token) =>
        SeedStoreVision.ReadAsync(frame, ReadSeedText, token);

    // The shop owns its prompts. Ordinary popup recovery must never accept or dismiss a transaction.
    public async ValueTask<Scene?> SeedShopAsync(Frame? frame, RunContext run, bool travelling, CancellationToken token)
    {
        if (!ReadyFrame(frame, run, true) || frame == null || !IsCurrent(frame)) return null;
        if (travelling && _vision.TeleportCrest(frame))
        {
            _arrival.Reset();
            Interrupt(run, "session.loading");
            _waitUntil = run.NowMs + 1000;
            return null;
        }
        var hits = await SeedShopVision.ReadAsync(frame, ReadSeedText, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return null;
        // Allow idle character and foliage animation while rejecting the arrival fade and camera pan.
        if (!travelling || !hits.TryGetValue("homeInside", out var hud)) _arrival.Reset();
        else if (_arrival.Ready(frame.Pixels, frame.Width, frame.Height, frame.Stride, frame.CapturedMs, changePercent: 15))
            hits["homeStable"] = hud;
        string page = hits.ContainsKey("shop") ? "seed.buy" : hits.ContainsKey("homeInside") ? "seed.approach" : "ap.unknown";
        run.Update(run.Live with { Page = page, Overlay = "", PageCapture = frame.CaptureId,
            PageMs = frame.CapturedMs, PageSource = frame.Source });
        return new(frame.Sequence, page, null, hits);
    }
}
