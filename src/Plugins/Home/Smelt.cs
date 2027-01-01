using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed class Smelt(GameSession game, ProductionOrder[] orders, HomeBuildings buildings, HomeSchedule schedule,
    string module, int targetBuilding, Action<int, DateTimeOffset, bool>? plan, string returnPage, int[] pending) : IActivity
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
    private int[] _required = [];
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
    private ProductionEvidence _maximum;
    private Scene? _pendingBatch;
    private Scene? _lastView;
    private bool _descending;
    private PixelRect? _thumb, _end;

    private (string Basic, string Shop) Kinds => module switch
    {
        "craft" => ("bench", "studio"), "cook" => ("pot", "kitchen"),
        "textile" => ("spinner", "weaver"), _ => ("furnace", "foundry")
    };

    private void SelectUnits(RunContext run)
    {
        var (basic, shop) = Kinds;
        var units = buildings.Numbers(basic).Select((n, i) => (Kind: basic, Number: n, Offset: i * 4))
            .Concat(buildings.Numbers(shop).Select(n => (Kind: shop, Number: n, Offset: 8))).ToArray();
        if (units.Count(u => u.Kind == basic) > 2 || units.Count(u => u.Kind == shop) > 1 ||
            units.DistinctBy(u => u.Number).Count() != units.Length)
        {
            run.Fail("smelt.ambiguous", $"{module} NO.{targetBuilding}");
            _partial = true;
            return;
        }
        _units = units.Where(u => (targetBuilding == 0 || targetBuilding == u.Number) &&
            (module == "smelt" || orders.Skip(u.Offset).Take(4).Any(o => o.Recipe >= 0))).ToArray();
        if (_units.Length == 0)
        {
            run.Fail("home.missing", $"{module} target={targetBuilding} candidates={string.Join(',', units.Select(u => u.Number))}");
            _partial = true;
        }
        else run.Stage("smelt.found", string.Join(", ", _units.Select(u => $"{u.Kind} NO.{u.Number}")));
    }
    private int _lastFree = -1, _continuity;

    public void Reset(long releasedAt)
    {
        game.Reset();
        _maximum.Reset();
        _lastView = null;
        _descending = false;
        _thumb = _end = null;
        _deadline = 0;
        if (Preparing) _phase = Phase.Inspect;
    }

    private void Next(Phase phase, RunContext run)
    {
        _maximum.Reset();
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
        var previousPageMs = run.Live.PageMs;
        var scene = await game.ObserveAsync(frame, run, cancel, awaitingReward: _phase == Phase.Claim,
            homeTarget: Label, identifyingBuilding: _phase == Phase.Identify,
            insideProduction: _phase is >= Phase.Inspect and <= Phase.Verify &&
                (_deadline - run.NowMs > 6000 || (Preparing && !_reselected))).ConfigureAwait(false);
        if (scene == null && run.Live.PageMs != previousPageMs) _maximum.Reset();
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
                if (!buildings.CanConfirm([.. _confirmed]) || _required.Except(_confirmed.Select(u => u.Number)).Any())
                    return run.Unavailable("smelt.unconfirmed", $"target={targetBuilding} pending={string.Join(',', _required)}");
                schedule.Index = buildings.ConfirmSmelters(schedule.Index, [.. _confirmed], DateTimeOffset.UtcNow);
                run.Stage("smelt.verified", string.Join(", ", _confirmed.Select(u => $"{u.Kind} NO.{u.Number}")));
                SelectUnits(run);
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
            run.Update(run.Live with { GoalIndex = Count, Status = _partial ? "task.partial" : "home.checked" });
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
            _maximum.Reset();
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
            // A cached miss gets one actual top-to-bottom inventory. The scan which
            // just finished below is consumed immediately, even on another miss.
            bool Missing(int number) => !buildings.Contains(Kinds.Basic, number) && !buildings.Contains(Kinds.Shop, number);
            if (buildings.Complete && targetBuilding > 0 && (Missing(targetBuilding) ||
                buildings.Contains(Kinds.Basic, targetBuilding) && pending.Any(Missing)))
            {
                run.Stage("home.rescan", $"{module} NO.{targetBuilding}");
                buildings.Clear();
            }
            if (!buildings.Complete)
            {
                if (!buildings.Scan(game, scene, run, schedule)) return StepResult.Continue;
                if (!buildings.Complete) return run.Unavailable("home.incompleteScan");
            }
            // Shops always use their own four orders. A missing sibling must not
            // block them, but a missing basic building can shift the order groups.
            if (targetBuilding > 0 && !buildings.Contains(Kinds.Shop, targetBuilding))
                _required = pending.Append(targetBuilding).Distinct().ToArray();
            if (module == "smelt") _probes = buildings.SmeltProbes(_required);
            if (!Probing && _required.Any(Missing))
                return run.Unavailable("home.missing", $"{module} target={targetBuilding} missing={string.Join(',', _required.Where(Missing))}");
            if (Probing) run.Stage("smelt.identify", string.Join(", ", _probes));
            else SelectUnits(run);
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
        string kind = Probing ? "cell" : _units[_unit].Kind;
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
        int steps = Probing ? buildings.ProbeScroll(number) : buildings.Scroll(kind, number);
        if (_scrolls == 0 && _jump.Start(game, scene, run, number, steps))
        {
            _scrolls = steps;
            return StepResult.Continue;
        }
        bool end = HomeBuildings.Lost(scene) || HomeBuildings.ReachedEnd(ref _lastBottom, HomeBuildings.Bottom(scene),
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
        _scrolls++;
        _jump.Next(game, scene, run);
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
        bool canProduce = free > 0 && free == _free && !Has("readySlot") && Has("produce");
        if (!canProduce) _maximum.Reset();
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
        if (!SmeltPlan.Selected(scene.Hits.Keys, order.Recipe, requireProduct: module != "smelt"))
        {
            _maximum.Reset();
            if (_phase != Phase.Select || Has("dimmed" + order.Recipe)) return;
            if (Retry(scene, run, "recipe" + order.Recipe)) return;
            // A second hit on the same inferred cell still shows another product.
            // Spend the existing reselection on a fresh view instead of repeating that click.
            if (module == "craft" && !_reselected && _retryAt == long.MaxValue &&
                scene.Hits.TryGetValue("catalog", out var grid) && Has("catalogThumb") &&
                scene.Hits.Keys.FirstOrDefault(k => k.StartsWith("metal", StringComparison.Ordinal)) is { } actual)
            {
                _reselected = true;
                run.Stage("smelt.recheck", $"NO.{_units[_unit].Number} slot={_item + 1} recipe={order.Recipe} actual={actual}");
                game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: Has("catalogBottom") ? 240 : -240), 750);
                Next(Phase.Inspect, run);
            }
            return;
        }
        if (module == "cook")
        {
            if (Has("qualityHigh") == Has("qualityLow"))
            {
                _maximum.Reset();
                return;
            }
            if (Has("qualityHigh") != order.High)
            {
                _maximum.Reset();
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
        if (_phase == Phase.Maximum && order.Quantity == 0 && canProduce && scene.AmountMissing)
        {
            int seconds = scene.BatchSeconds();
            if (_maximum.Confirm(scene.FrameId, seconds))
            {
                run.Stage("home.maxDuration", $"{module} NO.{_units[_unit].Number} recipe={order.Recipe} seconds={seconds}");
                Submit(0);
            }
            return;
        }
        _maximum.Reset();
        if (amount is <= 0 or > 500) return;
        if (_phase is Phase.Select or Phase.Quality && (order.Quantity == 0 || amount < order.Quantity))
        {
            _before = amount;
            if (game.Click(run, scene, "maximum", 800))
            {
                Next(Phase.Maximum, run);
                RecordMaximum();
            }
            return;
        }
        if (_phase == Phase.Verify)
        {
            if (_target > 0 && amount == _target && !Has("readySlot") && Retry(scene, run, "produce"))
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
                if (Retry(scene, run, "maximum")) RecordMaximum();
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
        else Submit(amount);

        void RecordMaximum()
        {
            if (order.Quantity == 0 && canProduce)
                _maximum.Begin(scene.FrameId, amount, scene.BatchSeconds());
        }

        void Submit(int quantity)
        {
            if (free != _free || !game.Click(run, scene, "produce", 900)) return;
            _target = quantity; // Unknown quantity allows queue verification only.
            _pendingBatch = scene;
            Next(Phase.Verify, run);
        }
    }

    public void Dispose() => game.Dispose();
}
