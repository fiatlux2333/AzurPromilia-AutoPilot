using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed partial class GameVision : IDisposable
{
    // Shared by offline diagnostics only. A still image never owns a capture or input endpoint.
    public static Frame Photograph(byte[] data)
    {
        using var image = Cv2.ImDecode(data, ImreadModes.Color);
        if (image.Empty()) throw new InvalidDataException("vision.image");
        int stride = checked(image.Width * 4);
        var bytes = new byte[checked(stride * image.Height)];
        using var target = Mat.FromPixelData(image.Height, image.Width, MatType.CV_8UC4, bytes);
        Cv2.CvtColor(image, target, ColorConversionCodes.BGR2BGRA);
        return new Frame(0, 0, 0, image.Width, image.Height, stride, bytes,
            new PixelRect(0, 0, image.Width, image.Height), CaptureMode.Auto, pooled: false);
    }

    private readonly ScreenRules rules;
    internal HudProfile WideHud { get; }
    internal bool Fury(Frame frame) => rules.Areas.TryGetValue("bossFury", out var zone) &&
        BossBar.Fury(frame, zone.Bounds(frame.Content), out _, out _, out _);
    private readonly ReadText readText;
    private readonly string? modelRoot;
    private readonly PageGraph? graph;
    private readonly string ocrEngine;
    private LineReader? model;
    private bool modelLoaded;
    private readonly MillLabels millLabels = new();
    internal RevivalProbe Revival { get; } = new();
    internal BuildingGrid Buildings { get; } = new();
    private readonly ArrowTemplates? arrows;

    internal bool TeleportCrest(Frame frame)
    {
        if (!rules.Templates.TryGetValue("teleportCrest", out var item)) return false;
        using var image = frame.View();
        return Raster.Template(image, rules.Areas[item.Rule.Area].Bounds(frame.Content), item.Pattern,
            item.Rule, frame.Content.Height / 1080d) != null;
    }

    internal bool MillReady(Frame frame)
    {
        using var analysis = new ScreenAnalysis(frame, rules, readText, Model, ocrEngine, graph);
        return analysis.MillBasket() != null;
    }

    public GameVision(string visualRoot, string locale, ReadText readText, string? modelRoot = null,
        PageGraph? graph = null, string ocrEngine = "onnx")
    {
        rules = ScreenRules.Load(visualRoot, locale);
        WideHud = rules.Hud with { ArcDeg = 98 };
        string arrowFile = Path.Combine(visualRoot, "..", "icons", "common", "player-arrow.png");
        if (!File.Exists(arrowFile))
            arrowFile = Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "icons", "common", "player-arrow.png");
        // The bundled crop points south.
        arrows = ArrowTemplates.Open(arrowFile, 180);
        this.readText = readText;
        this.modelRoot = modelRoot;
        this.graph = graph;
        this.ocrEngine = ocrEngine is "windows" or "hybrid" ? ocrEngine : "onnx";
    }

    private LineReader? Model() => ocrEngine == "windows" ? null : LocalReader();

    private LineReader? LocalReader()
    {
        if (!modelLoaded)
        {
            modelLoaded = true;
            model = LineReader.Open(modelRoot, rules);
        }
        return model;
    }

    // A targeted second read may use the bundled model when system OCR missed a short label.
    // Keep the normal page reader and client-wide OCR selection unchanged.
    internal IReadOnlyList<TextHit> RecheckText(Frame frame, PixelRect area, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ocrEngine == "onnx" || LocalReader() is not { } reader) return [];
        using var image = frame.View();
        return reader.Read(image, area, token) ?? [];
    }

    public ValueTask<IReadOnlyList<TextHit>> ReadHudText(Frame frame, PixelRect area, string locale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ocrEngine == "onnx" && Model() is { } reader)
        {
            using var image = frame.View();
            if (reader.Read(image, area, token) is { Count: > 0 } hits) return ValueTask.FromResult(hits);
        }
        return readText(frame, area, locale, token);
    }

    public async ValueTask<Scene> ObserveAsync(Frame frame, string? previousPage, string? targetPage,
        CancellationToken token, TeleportRead detail = TeleportRead.None, bool probeRevive = false, bool millLocal = false,
        bool pendingCard = false, bool farm = false, bool stationaryProbe = false, bool readEgg = true)
    {
        token.ThrowIfCancellationRequested();
        bool local = millLocal && previousPage == "ap.mill" && targetPage == "ap.mill" && !probeRevive;
        if (!local) millLabels.Clear();
        using var analysis = new ScreenAnalysis(frame, rules, readText, LocalReader, ocrEngine, graph, local ? millLabels : null, arrows, Buildings);
        var scene = await analysis.RecognizeAsync(previousPage, targetPage, token, detail, probeRevive, pendingCard,
            farm || probeRevive ? Revival : null, stationaryProbe, farm, readEgg).ConfigureAwait(false);
        if (scene.Page != "ap.buildings" || scene.Overlay != null) Buildings.Reset();
        return scene;
    }

    public (bool Locked, bool Combo)? ReadCombat(Frame frame) => CombatMarks.Read(frame, rules);
    public bool? ReadLockCrop(Frame frame) => CombatMarks.ReadLockCrop(frame, rules);

    // Use the same camera signals for authoring and playback. An idle character
    // can face the opposite direction, so the player arrow is never a substitute.
    public double? FarmCamera(Frame frame, Scene scene, MapLocator? locator, WorldPoint? point, double score)
    {
        if (scene.FrameId != frame.Sequence || scene.Page != "ap.world" || scene.Overlay != null ||
            scene.MiniMap is not { } mini) return null;
        var registered = point is { } p ? locator?.ReadCamera(frame, scene, p, score) : null;
        if (registered is { Reliable: true } measured)
            return scene.CameraDeg is double yaw && Math.Abs(Geometry.Turn(yaw, measured.Angle)) <= 8
                ? yaw : measured.Angle;
        // A weak registration can disagree with a clear pair of cone edges.
        // Recheck the wider arc seen in the recorded HUD before accepting an outlier.
        if (scene.CameraDeg is double direct &&
            (registered == null || Math.Abs(Geometry.Turn(direct, registered.Value.Angle)) <= 12)) return direct;
        var wide = Compass.Camera(frame, mini, WideHud);
        if (wide is double alternate && (registered == null ||
            Math.Abs(Geometry.Turn(alternate, registered.Value.Angle)) <= 12)) return alternate;
        return scene.CameraDeg is double primary && wide is double other &&
            Math.Abs(Geometry.Turn(primary, other)) <= 8 ? primary : null;
    }

    public bool HasWorldCompass(Frame frame)
    {
        using var screen = new ScreenAnalysis(frame, rules, readText, LocalReader, ocrEngine, graph);
        return screen.DetectCompass() != null;
    }
    internal OpenCvSharp.Point? Star1080(Frame frame) => CombatMarks.Star1080(frame, rules);

    public void Dispose()
    {
        model?.Dispose();
        arrows?.Dispose();
        rules.Dispose();
    }
}
