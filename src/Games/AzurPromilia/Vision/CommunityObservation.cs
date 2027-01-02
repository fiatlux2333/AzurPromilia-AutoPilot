using Apap.Core;
using Apap.Games.AzurPromilia.Base;
using OpenCvSharp;
using static Apap.Games.AzurPromilia.CommunityProgram;

namespace Apap.Games.AzurPromilia.Vision;

// Keep the last frame across attempts, but never reuse its evidence.
public sealed class CommunityObservation : IDisposable
{
    private long _capture = -1, _sequence = -1;
    private SceneResult? _candidate;
    private ConfirmTracker? _confirmation;
    private SceneRequest? _request;
    private Mat? _pickup;
    private readonly PositionContinuity _position = new();
    private readonly Dictionary<AtlasInfo, MapLocator> _locators = [];
    private AtlasInfo? _atlas;
    private double _speed;

    public void Begin(SceneRequest request, string content, GameAssets? assets = null, Settings? settings = null)
    {
        Reset();
        _request = request;
        if (request.Where?.ContainsKey("interact") == true)
            _pickup ??= EggReader.LoadPickupIcon(content);
        if (request.Location is not { } location) return;
        if (assets?.MapPath == null || settings == null) throw new DataError("atlas.required");
        var atlas = assets.Atlas;
        if (atlas.Id != location.MapId || atlas.Version != location.MapVersion) throw new DataError("route.version");
        if (location.Target is { } target && !atlas.Contains(target)) throw new DataError("community.range");
        // One matcher per requested map for this run. Alternating branches must not keep reloading the atlas.
        if (!_locators.ContainsKey(atlas)) _locators.Add(atlas, assets.OpenLocator(settings));
        _atlas = atlas;
        _speed = settings.MoveMetersPerSecond;
    }

    public void Dispose()
    {
        _pickup?.Dispose();
        foreach (var locator in _locators.Values) locator.Dispose();
        _locators.Clear();
    }

    public void Reset()
    {
        _candidate = null;
        _confirmation = null;
        _position.RecheckAfterMap();
    }

    private SceneResult? Locate(Frame frame, Scene scene, LocationRequest location, CancellationToken token)
    {
        // Never seed the search with the requested point or an editor selection. Both samples must
        // pass global matching and the same continuity check used to recover a lost position.
        var atlas = _atlas!;
        var fix = scene.InCombat || BossBar.Read(frame).HasValue ? null :
            _locators[atlas].LocateMini(frame, scene, null, true, token);
        if (fix is not { Position: { } point } || !atlas.Contains(point))
        {
            Reset();
            return null;
        }
        double? distance = location.Target is { } goal ? atlas.DistanceMeters(point, goal) : null;
        bool? matched = distance.HasValue ? distance <= location.RadiusM : null;
        if (matched == false && !_request!.ReportMismatch)
        {
            Reset();
            return null;
        }
        if (_candidate == null || _candidate.Matched != matched)
        {
            Reset();
            _candidate = new(scene.Page, matched);
        }
        var check = _position.Check(scene, frame.CapturedMs, frame.CaptureId, 0, fix, _speed, false);
        if (check != PositionCheck.Accept)
        {
            if (check != PositionCheck.Wait) Reset();
            return null;
        }
        var result = _candidate with { Location = new(atlas.Id, atlas.Version, point.X, point.Y, distance) };
        Reset();
        return result;
    }

    // Only request interaction OCR when the author needs it. Use the existing on-foot check for stale flight hints.
    private static ValueTask<Scene> WorldAsync(GameVision vision, Frame frame, bool interact, CancellationToken token) =>
        vision.ObserveAsync(frame, null, interact ? "ap.interact" : "ap.world", token, farm: true, readEgg: false);

    private static bool Clear(Scene scene, Frame frame) => scene.FrameId == frame.Sequence &&
        scene.Overlay == null && !scene.Transition && (scene.Page != "ap.world" || scene.MiniMap != null);

    private readonly struct Signals(Scene scene, Frame frame, bool boss, Mat? pickup)
    {
        public bool Read(string name) => name switch
        {
            "combat" => scene.InCombat || boss,
            "enemyBar" => scene.EnemyBarVisible,
            "bossBar" => boss,
            // Mount keys share the bottom-right strip with the on-foot skill labels.
            "skillHud" => !scene.Mounted && BossBar.SkillHudVisible(frame),
            "mounted" => scene.Mounted,
            "flying" => scene.Flying,
            "interact" => scene.Hits.ContainsKey("interact") || pickup != null && EggReader.ReadPickup(frame, pickup).Rows > 0,
            _ => throw new DataError("community.schema")
        };
    }

    // The author diagnostic reads one still image. It never advances a node or counts as continuous confirmation.
    public static async Task<Dictionary<string, bool>?> ProbeAsync(GameVision vision, Frame frame, string content, CancellationToken token)
    {
        var scene = await WorldAsync(vision, frame, true, token).ConfigureAwait(false);
        if (!Clear(scene, frame) || scene.Page != "ap.world") return null;
        using var pickup = EggReader.LoadPickupIcon(content);
        var signals = new Signals(scene, frame, BossBar.Read(frame).HasValue, pickup);
        return WorldSignals.ToDictionary(name => name, signals.Read);
    }

    public async ValueTask<SceneResult?> ReadAsync(GameVision vision, Frame frame, CancellationToken token)
    {
        var request = _request ?? throw new InvalidOperationException();
        if (_capture == frame.CaptureId && _sequence == frame.Sequence) return null;
        if (_capture != frame.CaptureId) Reset();
        (_capture, _sequence) = (frame.CaptureId, frame.Sequence);
        // An untargeted read also checks the map header. Preserve the world-only fast path.
        string? target = request.Pages is ["ap.world"] ? "ap.world" : null;
        var scene = request.Where is { } conditions
            ? await WorldAsync(vision, frame, conditions.ContainsKey("interact"), token).ConfigureAwait(false)
            : await vision.ObserveAsync(frame, null, target, token, readEgg: false).ConfigureAwait(false);
        if (!Clear(scene, frame) || !request.Pages.Contains(scene.Page))
        {
            Reset();
            return null;
        }
        if (request.Location is { } location) return Locate(frame, scene, location, token);
        bool? matched = null;
        if (request.Where is { } where)
        {
            // A missing enemy bar is inconclusive even when the author requests onMismatch.
            if (where.ContainsKey("enemyBar") && !scene.EnemyBarVisible)
            {
                Reset();
                return null;
            }
            bool checkBoss = where.ContainsKey("combat") || where.ContainsKey("bossBar");
            var signals = new Signals(scene, frame, checkBoss && BossBar.Read(frame).HasValue, _pickup);
            matched = where.All(pair => signals.Read(pair.Key) == pair.Value);
            if (matched == false && !request.ReportMismatch)
            {
                Reset();
                return null;
            }
        }
        if (_candidate?.Page != scene.Page || _candidate.Matched != matched)
        {
            _candidate = new(scene.Page, matched);
            _confirmation = new(request.StableFrames, request.StableFrames);
        }
        return _confirmation!.Push(true) ? _candidate : null;
    }
}
