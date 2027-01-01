using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed partial class HomeBuildings
{
    internal static string? Bottom(Scene scene) => scene.Hits.Keys.FirstOrDefault(k => k.StartsWith("buildingBottom.", StringComparison.Ordinal));

    private static void ScrollDown(GameSession game, Scene scene, RunContext run, bool retracing) =>
        game.Act(run, scene, new(InputKind.Scroll, From: scene.Hits["buildingList"].Center,
            Value: retracing || scene.Hits.ContainsKey("buildingGeometry") ? -120 : -240), 850);

    // A cached jump can skip the target. Retry once from the top without the offset.
    internal struct Jump
    {
        private int _target;
        private bool _walk;

        internal void Next(GameSession game, Scene scene, RunContext run) => ScrollDown(game, scene, run, _walk);

        internal bool Start(GameSession game, Scene scene, RunContext run, int target, int steps)
        {
            if (_walk || steps is <= 0 or > 36 || scene.Hits.ContainsKey("buildingGeometry")) return false;
            _target = target;
            game.Act(run, scene, new(InputKind.Scroll, From: scene.Hits["buildingList"].Center, Value: -240 * steps), 1200);
            return true;
        }

        internal void Found(HomeBuildings buildings, HomeSchedule schedule, string kind, int number, int scroll)
        {
            bool corrected = _target == number;
            this = default;
            if (!corrected || !buildings.Complete || scroll is < 0 or > 36 ||
                !buildings._positions.TryGetValue((kind, number), out int old) || old == scroll) return;
            buildings._positions[(kind, number)] = scroll;
            var index = schedule.Index;
            schedule.Index = buildings.Snapshot(index, index.BuildingsChecked);
        }

        internal bool Retry(GameSession game, Scene scene, RunContext run, bool end, ref int scrolls, ref string? bottom)
        {
            if (_walk || _target == 0 && !Lost(scene)) return false;
            if (!end && scene.Hits.Keys.Where(k => k.StartsWith("cell.", StringComparison.Ordinal))
                .Select(k => int.TryParse(k.AsSpan(5), out int n) ? n : 0).DefaultIfEmpty().Min() <= _target) return false;
            _walk = true;
            scrolls = 0;
            bottom = null;
            game.Act(run, scene, new(InputKind.Scroll, From: scene.Hits["buildingList"].Center, Value: 2400), 1100);
            return true;
        }
    }

    internal static bool Lost(Scene scene) => !scene.Hits.Keys.Any(k => k.StartsWith("row.", StringComparison.Ordinal));

    internal bool Scan(GameSession game, Scene scene, RunContext run, HomeSchedule schedule)
    {
        if (!NewScanFrame(scene.FrameId)) return false;
        var hits = scene.Hits;
        var center = hits["buildingList"].Center;
        run.Status("home.scanning");
        if (_anchor == null && !hits.ContainsKey("buildingTop"))
        {
            if (!CanReturnToTop()) { Clear(); return true; }
            game.Act(run, scene, new(InputKind.Scroll, From: center, Value: 2400), 1100);
            return false;
        }
        var row = _anchor != null && hits.ContainsKey(_anchor) ? _anchor :
            hits.Keys.FirstOrDefault(k => k.StartsWith("row.", StringComparison.Ordinal));
        if (row == null)
        {
            if (!Retrace()) return true;
            game.Act(run, scene, new(InputKind.Scroll, From: center, Value: 2400), 1100);
            return false;
        }
        ObservePosition(row, hits[row].Center.Y, Math.Max(2, hits["buildingList"].Height / 100));
        foreach (var key in hits.Keys) Add(key, _scrolls);
        if (ObserveRows(Bottom(scene), game.BuildingRowMoved || hits.ContainsKey("shortRow")))
        {
            if (!Complete)
            {
                Clear();
                return true;
            }
            schedule.Index = Save(schedule.Index, DateTimeOffset.UtcNow);
            run.Stage("home.inventory", string.Join(", ", _positions.OrderBy(p => p.Key.Number)
                .Select(p => $"{p.Key.Kind} NO.{p.Key.Number}@{p.Value}" + (_covered.ContainsKey(p.Key.Number) ? " (history)" : ""))));
            return true;
        }
        ScrollDown(game, scene, run, _retraced);
        return false;
    }
}
