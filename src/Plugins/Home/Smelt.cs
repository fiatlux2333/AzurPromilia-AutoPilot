using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed class Smelt(GameSession game, ProductionOrder[] orders, HomeBuildings buildings, HomeSchedule schedule,
    string module, int targetBuilding, Action<int, DateTimeOffset, bool>? plan, string returnPage) : IActivity
{
    public string Label => "ap.smelt";
    public int Actions => _actions;
    public int Count => 3;
    private enum Phase { Scan, Locate, Enter, Identify, Inspect, Claim, Select, Quality, Maximum, Adjust, Verify, Return }
    private Phase _phase;
    private bool Preparing => _phase is >= Phase.Select and <= Phase.Adjust;
    private bool _reselected;
    private int _topAttempts;
    private readonly List<(string Kind, int Number)> _confirmed = [];
    private int[] _probes = [];
    private int _probe;
    private bool Probing => _probe < _probes.Length;
    private long _identifyAt;
    private long _retryAt;
    private int _before, _dismissals, _tabClicks;
    private string _button = "";
    private (string Kind, int Number, int Offset)[] _units = [];
    private int _unit, _item, _free, _expected, _target, _actions, _scrolls;
    private string? _lastBottom;
    private HomeBuildings.Jump _jump;
    private long _deadline, _frame = -1;
    private bool _partial;
    private QueueTime _queue = new();
    private Scene? _pendingBatch;
    private Scene? _lastView;
    private bool _descending;
    private PixelRect? _thumb, _end;

    private void SelectUnits()
    {
        var (basic, shop) = module switch
        {
            "craft" => ("bench", "studio"), "cook" => ("pot", "kitchen"),
            "textile" => ("spinner", "weaver"), _ => ("furnace", "foundry")
        };
        var units = buildings.Numbers(basic).Select((n, i) => (Kind: basic, Number: n, Offset: i * 4))
            .Concat(buildings.Numbers(shop).Select(n => (Kind: shop, Number: n, Offset: 8))).ToArray();
        if (units.Count(u => u.Kind == basic) > 2 || units.Count(u => u.Kind == shop) > 1 ||
            units.DistinctBy(u => u.Number).Count() != units.Length) { _partial = true; return; }
        _units = units.Where(u => (targetBuilding == 0 || targetBuilding == u.Number) &&
            (module == "smelt" || orders.Skip(u.Offset).Take(4).Any(o => o.Recipe >= 0))).ToArray();
        if (_units.Length == 0) _partial = true;
    }
    private int _lastFree = -1, _continuity;

    public void Reset(long releasedAt)
    {
        game.Reset();
        _lastView = null;
        _descending = false;
        _thumb = _end = null;
        _deadline = 0;
        if (Preparing) _phase = Phase.Inspect;
    }

    private void Next(Phase phase, RunContext run)
    {
        _phase = phase;
        _tabClicks = 0;
        _lastFree = -1;
        _retryAt = run.NowMs + (phase == Phase.Verify ? 3500 : 2000);
        _deadline = run.NowMs + (phase is Phase.Scan or Phase.Locate ? 90000 : phase == Phase.Return ? 30000 : 12000);
    }

    private bool Retry(Scene scene, RunContext run, string hit)
    {
        if (run.NowMs < _retryAt || !game.Click(run, scene, hit, 1000)) return false;
        _retryAt = long.MaxValue;
        _lastFree = -1;
        return true;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_deadline == 0)
        {
            Next(_phase, run);
            if (_phase is Phase.Verify or Phase.Claim) _retryAt = long.MaxValue;
        }
        if (run.NowMs > _deadline)
        {
            if (_phase is Phase.Scan or Phase.Return || Probing) return run.Unavailable("home.timeout");
            string detail = $"NO.{_units[_unit].Number} / {_phase}";
            if (_item < 4)
            {
                var order = orders[_units[_unit].Offset + _item];
                detail += $" slot={_item + 1} recipe={order.Recipe} high={order.High} quantity={order.Quantity}";
            }
            if (_lastView is { } view)
                detail += $" last={view.Page}#{view.FrameId} overlay={view.Overlay ?? "-"} hits={string.Join(',', view.Hits.Keys)}";
            if (Preparing && !_reselected)
            {
                _reselected = true;
                run.Stage("smelt.recheck", detail);
                Next(Phase.Inspect, run);
                return StepResult.Continue;
            }
            run.Fail("smelt.unconfirmed", detail);
            _partial = true;
            if (Preparing || (_phase == Phase.Inspect && _reselected))
            {
                AdvanceItem();
                Next(Phase.Inspect, run);
                return StepResult.Continue;
            }
            if (_queue.End != default) plan?.Invoke(_units[_unit].Number, _queue.End, _queue.Estimated);
            FinishUnit(run);
            return StepResult.Continue;
        }
        var scene = await game.ObserveAsync(frame, run, cancel, awaitingReward: _phase == Phase.Claim,
            homeTarget: Label, identifyingBuilding: _phase == Phase.Identify,
            insideProduction: _phase is >= Phase.Inspect and <= Phase.Verify &&
                (_deadline - run.NowMs > 6000 || (Preparing && !_reselected))).ConfigureAwait(false);
        if (game.BlockedReason is { } blocked) return run.Unavailable(blocked);
        if (_continuity != game.Discontinuity)
        {
            _continuity = game.Discontinuity;
            _lastFree = -1;
            if (_phase is Phase.Claim or Phase.Verify) _retryAt = long.MaxValue;
            if (Preparing) Next(Phase.Inspect, run);
        }
        if (scene == null || scene.FrameId == _frame) return StepResult.Continue;
        _frame = scene.FrameId;
        _lastView = scene;
        if (_phase is Phase.Enter or Phase.Identify && scene.Page == "ap.buildings" &&
            scene.Overlay == null && !scene.Hits.ContainsKey("danger") && Retry(scene, run, _button))
        {
            _identifyAt = run.NowMs + 3000;
            return StepResult.Continue;
        }
        if (_phase == Phase.Identify)
        {
            if (scene.Overlay != null || scene.Hits.ContainsKey("danger")) return StepResult.Continue;
            int number = _probes[_probe];
            bool furnace = scene.Hits.ContainsKey("furnaceTitle"), foundry = scene.Hits.ContainsKey("foundryTitle");
            if (scene.Page == Label && furnace != foundry)
            {
                string kind = furnace ? "furnace" : "foundry";
                _confirmed.Add((kind, number));
            }
            else if (run.NowMs < _identifyAt) return StepResult.Continue;
            else if (scene.Page == "ap.buildings") return run.Unavailable("smelt.unconfirmed", $"NO.{number}");
            run.Stage("smelt.identify", $"NO.{number} / {scene.Page} / {furnace} / {foundry}");
            game.Key(run, scene, "menu", 1000);
            _probe++;
            if (!Probing)
            {
                if (SmeltPlan.Conflicts(_confirmed).Length > 0) return run.Unavailable("smelt.ambiguous");
                if (!buildings.CanConfirm([.. _confirmed])) return run.Unavailable("smelt.unconfirmed");
                schedule.Index = buildings.ConfirmSmelters(schedule.Index, [.. _confirmed], DateTimeOffset.UtcNow);
                run.Stage("smelt.verified", string.Join(", ", _confirmed.Select(u => $"{u.Kind} NO.{u.Number}")));
                SelectUnits();
            }
            BeginUnit(run);
            return StepResult.Continue;
        }
        if (_phase is Phase.Scan or Phase.Locate or Phase.Return)
        {
            var state = game.Navigation.Go(game, scene, _phase == Phase.Return ? returnPage : "ap.buildings", run);
            if (state == NavigationState.Unavailable) return run.Unavailable("nav.unavailable");
            if (state != NavigationState.Ready) return StepResult.Continue;
            if (_phase != Phase.Return) return Search(scene, run);
            run.Update(run.Live with { GoalIndex = Count, Status = "home.checked" });
            return _partial ? StepResult.Partial : StepResult.Done;
        }
        if (_phase == Phase.Claim && scene.Overlay == "ap.settlement")
        {
            _retryAt = long.MaxValue;
            _lastFree = -1;
            if (_dismissals < 3 && game.Click(run, scene, "dismiss", 1100)) _dismissals++;
            return StepResult.Continue;
        }
        if (scene.Page != Label || scene.Overlay != null || scene.Hits.ContainsKey("danger") || !scene.Hits.ContainsKey(_units[_unit].Kind + "Title"))
        {
            _lastFree = -1;
            if (_phase is Phase.Verify or Phase.Claim) _retryAt = long.MaxValue;
            return StepResult.Continue;
        }
        if (_phase == Phase.Enter) Next(Phase.Inspect, run);
        Process(scene, run);
        return StepResult.Continue;
    }

    private StepResult Search(Scene scene, RunContext run)
    {
        var hits = scene.Hits;
        if (_phase == Phase.Scan)
        {
            if (!buildings.Complete)
            {
                if (!buildings.Scan(game, scene, run, schedule)) return StepResult.Continue;
                if (!buildings.Complete) return run.Unavailable("home.incompleteScan");
            }
            if (module == "smelt") _probes = SmeltPlan.Conflicts(buildings.Smelters);
            if (!Probing) SelectUnits();
            run.Stage(Probing ? "smelt.identify" : "smelt.found", string.Join(", ", _units.Select(u => $"{u.Kind} NO.{u.Number}")));
            BeginUnit(run);
            return StepResult.Continue;
        }
        if (_scrolls == 0 && !hits.ContainsKey("buildingTop"))
        {
            if (_topAttempts++ >= 4) return run.Unavailable("home.topMissing");
            game.Act(run, scene, new(InputKind.Scroll, From: hits["buildingList"].Center, Value: 2400), 1100);
            return StepResult.Continue;
        }
        _topAttempts = 0;
        int number = Probing ? _probes[_probe] : _units[_unit].Number;
        string kind = Probing ? buildings.Smelters.First(u => u.Number == number).Kind : _units[_unit].Kind;
        // The list can be obscured. Use only a live, row-anchored cell and verify its title inside.
        string key = $"{kind}.{number}";
        if (Probing || !hits.ContainsKey(key)) key = "cell." + number;
        if (game.Click(run, scene, key, 1000))
        {
            _jump.Found(buildings, schedule, kind, number, _scrolls);
            run.Stage("smelt.enter", $"NO.{number}");
            _identifyAt = run.NowMs + 3000;
            _button = key;
            Next(Probing ? Phase.Identify : Phase.Enter, run);
            return StepResult.Continue;
        }
        int steps = buildings.Scroll(kind, number);
        if (_scrolls == 0 && _jump.Start(game, scene, run, number, steps))
        {
            _scrolls = steps;
            return StepResult.Continue;
        }
        bool end = HomeBuildings.ReachedEnd(ref _lastBottom, HomeBuildings.Bottom(scene),
            game.BuildingRowMoved || hits.ContainsKey("shortRow")) || _scrolls >= 36;
        if (_jump.Retry(game, scene, run, end, ref _scrolls, ref _lastBottom)) return StepResult.Continue;
        if (end)
        {
            if (Probing) return run.Unavailable("home.incompleteScan", $"NO.{number}");
            _partial = true;
            run.Fail("home.incompleteScan");
            FinishUnit(run);
            return StepResult.Continue;
        }
        if (!hits.Keys.Any(k => k.StartsWith("row.", StringComparison.Ordinal))) return StepResult.Continue;
        _scrolls++;
        game.Act(run, scene, new(InputKind.Scroll, From: hits["buildingList"].Center, Value: -240), 850);
        return StepResult.Continue;
    }

    private void BeginUnit(RunContext run)
    {
        _lastView = null;
        _jump = default;
        _lastBottom = null;
        _queue = new();
        _pendingBatch = null;
        _item = _scrolls = 0;
        _reselected = false;
        _descending = false;
        _thumb = _end = null;
        Next(Probing || _unit < _units.Length ? Phase.Locate : Phase.Return, run);
    }

    private void AdvanceItem()
    {
        _item++;
        _reselected = _descending = false;
        _thumb = _end = null;
    }

    private void FinishUnit(RunContext run)
    {
        run.Update(run.Live with { GoalIndex = ++_unit, Status = "home.checked" });
        BeginUnit(run);
    }

    private void Process(Scene scene, RunContext run)
    {
        bool Has(string key) => scene.Hits.ContainsKey(key);
        int free = scene.HomeFreeSlots;
        if (free < 0) { _lastFree = -1; return; }
        if (_phase is Phase.Inspect or Phase.Claim or Phase.Verify && _lastFree != free)
        {
            _lastFree = free;
            return;
        }
        if (_phase is Phase.Verify or Phase.Claim && free != _free) _retryAt = long.MaxValue;
        if (_phase == Phase.Claim)
        {
            if (free == _free) Retry(scene, run, _button);
            if (free <= _free) return;
            _queue.Collected();
            run.Stage("smelt.collected");
            Next(Phase.Inspect, run);
        }
        if (_phase == Phase.Verify && free != _free)
        {
            if (free != _free - 1 || _pendingBatch == null) return;
            _queue.Add(_pendingBatch.BatchSeconds(), DateTimeOffset.UtcNow);
            _pendingBatch = null;
            run.Stage(run.Live with { CompletedActions = ++_actions, Status = "smelt.scheduled" }, $"actions={_actions}");
            AdvanceItem();
            Next(Phase.Inspect, run);
        }
        int offset = _units[_unit].Offset;
        if (_phase == Phase.Inspect)
        {
            _free = free;
            for (int i = 0; i < 4; i++)
                if (game.Click(run, scene, "basket" + i, 850))
                {
                    _button = "basket" + i;
                    _dismissals = 0;
                    Next(Phase.Claim, run);
                    return;
                }
            if (Has("readySlot")) return;
            if (_queue.NeedsReading) _queue.Observe(free, scene.QueueSeconds(), DateTimeOffset.UtcNow);
            if (free > 0 && _item < 4 && module is "craft" or "cook" && !Has("tabReady"))
            {
                if (_tabClicks < 3 && game.Click(run, scene, "catalogTab", 1200)) _tabClicks++;
                return;
            }
            while (free > 0 && _item < 4)
            {
                int id = orders[offset + _item].Recipe;
                if (id >= 0)
                {
                    if (module is "craft" or "cook" && !Has("recipe" + id))
                    {
                        if (!scene.Hits.TryGetValue("catalog", out var grid)) return;
                        _descending |= Has("catalogTop");
                        if (_descending && scene.Hits.TryGetValue("catalogBottom", out var end))
                        {
                            if (_end != end) { _end = end; return; }
                        }
                        else
                        {
                            _end = null;
                            // Only actual downward movement extends the search deadline. A missed
                            // wheel event retries in the same direction, even with identical OCR.
                            if (_descending && scene.Hits.TryGetValue("catalogThumb", out var thumb) &&
                                (_thumb == null || thumb.Y > _thumb.Value.Y))
                            {
                                _thumb = thumb;
                                Next(Phase.Inspect, run);
                            }
                            game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: _descending ? -240 : 2400), 750);
                            return;
                        }
                    }
                    _descending = false;
                    _thumb = _end = null;
                    if (Has("dimmed" + id))
                    {
                        run.Stage("home.dimmed");
                        AdvanceItem();
                        continue;
                    }
                    if (game.Click(run, scene, "recipe" + id, 500))
                    {
                        Next(Phase.Select, run);
                        return;
                    }
                    _partial = true;
                    run.Stage("smelt.absent", $"{_item + 1}");
                }
                AdvanceItem();
            }
            plan?.Invoke(_units[_unit].Number, _queue.End, _queue.Estimated);
            FinishUnit(run);
            return;
        }
        var order = orders[offset + _item];
        string product = "metal" + order.Recipe, selected = "selectedRecipe" + order.Recipe;
        if ((!Has(product) && !Has(selected)) || scene.Hits.Keys.Any(k =>
            k.StartsWith("metal", StringComparison.Ordinal) && k != product ||
            k.StartsWith("selectedRecipe", StringComparison.Ordinal) && k != selected))
        {
            if (_phase == Phase.Select && !Has("dimmed" + order.Recipe)) Retry(scene, run, "recipe" + order.Recipe);
            return;
        }
        if (module == "cook")
        {
            if (Has("qualityHigh") == Has("qualityLow")) return;
            if (Has("qualityHigh") != order.High)
            {
                string toggle = order.High ? "qualityLow" : "qualityHigh";
                if (_phase == Phase.Select && game.Click(run, scene, toggle, 900)) Next(Phase.Quality, run);
                else if (_phase == Phase.Quality) Retry(scene, run, toggle);
                return;
            }
        }
        if (Has("shortage") || Has("dimmed" + order.Recipe))
        {
            if (_phase == Phase.Verify) return;
            run.Stage("smelt.shortage", $"{_item + 1}");
            AdvanceItem();
            Next(Phase.Inspect, run);
            return;
        }
        int amount = scene.HomeAmount();
        if (amount is <= 0 or > 500) return;
        if (_phase is Phase.Select or Phase.Quality && (order.Quantity == 0 || amount < order.Quantity))
        {
            _before = amount;
            if (game.Click(run, scene, "maximum", 800)) Next(Phase.Maximum, run);
            return;
        }
        if (_phase == Phase.Verify)
        {
            if (amount == _target && !Has("readySlot") && Retry(scene, run, "produce"))
                _pendingBatch = scene;
            return;
        }
        if (_phase is Phase.Select or Phase.Quality) _target = order.Quantity;
        else if (_phase == Phase.Maximum)
        {
            // MAX can already be selected, including when stock only allows one.
            if (amount < _before) return;
            if (amount == _before && _retryAt != long.MaxValue)
            {
                Retry(scene, run, "maximum");
                return;
            }
            _target = SmeltPlan.Quantity(order.Quantity, amount);
        }
        else if (amount != _expected)
        {
            if (amount == _before) Retry(scene, run, _button);
            return;
        }
        if (amount != _target)
        {
            bool minimum = _phase == Phase.Maximum && amount - _target > _target && Has("minimum");
            string button = minimum ? "minimum" : amount > _target ? "minus" : "plus";
            if (!game.Click(run, scene, button, 500)) return;
            _before = amount;
            _button = button;
            _expected = minimum ? 1 : amount + Math.Sign(_target - amount);
            Next(Phase.Adjust, run);
        }
        else if (free == _free && game.Click(run, scene, "produce", 900))
        {
            _pendingBatch = scene;
            Next(Phase.Verify, run);
        }
    }

    public void Dispose() => game.Dispose();
}
