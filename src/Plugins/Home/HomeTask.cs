using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed partial class HomeTask(GameSession game, Job job, HomeSchedule schedule, HomeBuildings buildings,
    Action<int, DateTimeOffset, bool> armVisit, string returnPage) : IActivity
{
    public static bool Accepts(Job job) => string.IsNullOrEmpty(job.RouteId) && !job.Resume &&
        MillOrder.ValidMode(job) &&
        (job.Plugin == "hatch" && (!job.Loop || job.Rounds == 1) || job.Plugin == "mill" && job.Recipe is >= 0 and < 7 && job.Quantity is >= 0 and <= 99 &&
            job.IntervalSec is >= 0 and <= 86400 && (!job.Loop || job.Rounds == 1) &&
            (job.Recipes == null || job.Recipes.Length is >= 1 and <= 7 && job.Recipes.All(i => i is >= 0 and < 7) &&
                job.Recipes.Distinct().Count() == job.Recipes.Length));

    public int Actions => _hatch ? 0 : _completed;
    private readonly QueueTime _queue = new();
    private enum Phase { Search, Enter, Inspect, Select, Quality, Quantity, RefreshQuality, Card, Result, Verify, Leave, Return, Wait, SettleQueue, Measure, Sleep }
    private Phase _phase;
    private readonly HashSet<string> _visited = [];
    private readonly bool _hatch = job.Plugin == "hatch";
    private readonly MillOrder _order = new(job.Recipes ?? [job.Recipe]);
    private int _completed, _basket;
    private long _retryAt;
    private string? _entry;
    private bool _closing;
    private Scene? _pendingBatch;
    private ProductionEvidence _maximum;
    private string? _maximumQuality;
    private (int Target, int Amount, string? Quality)? _sample;
    private bool _monitoring;
    private long _nextBasketProbe;
    private bool _refreshRetry;
    private int _retriedOrder = -1;
    private string? _originalQuality;
    private int _qualityClicks;
    private bool _probeMinimum, _probeTail, _tailBatch;
    private long? _shortageFrame;
    private int Recipe => _order.Current ?? throw new InvalidOperationException();
    private int _continuity, _buildings, _scrolls, _egg, _idle, _submits, _claims;
    private int _expected, _lastFree = -1;
    private long _lastObservation = -1;
    private string? _lastBottom;
    private HomeBuildings.Jump _jump;
    private int _topAttempts;
    private long _deadline;
    private bool _partial;
    public string Label => "ap." + job.Plugin;
    public int Count => _hatch ? 3 : 1;

    public void Reset(long releasedAt)
    {
        game.Reset();
        if (_phase == Phase.Sleep) return;
        Recheck();
        if (_phase != Phase.Wait) _deadline = 0;
    }

    private void Recheck()
    {
        _maximum.Reset();
        _order.ResetEvidence();
        _shortageFrame = null;
        if (_phase != Phase.Enter) _retryAt = 0;
        _sample = null;
        _lastObservation = _lastFree = -1;
        if (_phase == Phase.Card) _phase = Phase.Verify;
        // Re-read the slots before selecting again. Never replay a pending submission or card confirmation.
        if (_phase is Phase.Select or Phase.Quality or Phase.Quantity or Phase.Inspect or Phase.Measure)
        {
            if (_hatch && _pass == NestPass.Fill) ResumeEggList();
            _phase = Phase.Enter;
        }
    }

    private void Next(Phase phase, RunContext run, int timeout = 9000)
    {
        _maximum.Reset();
        _phase = phase;
        _retryAt = run.NowMs + 2200;
        _sample = null;
        if (phase == Phase.RefreshQuality)
        {
            _refreshRetry = false;
            if (job.MillUntilEmpty) timeout = 3500;
        }
        _lastFree = -1;
        _deadline = run.NowMs + timeout;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (!_started || _phase == Phase.Sleep)
        {
            if (_started && DateTimeOffset.UtcNow < _wake) return StepResult.Continue;
            BeginVisit(run);
            if (_phase == Phase.Sleep) return StepResult.Continue;
        }
        if (_deadline == 0) _deadline = run.NowMs + 60000;
        if (_phase == Phase.Wait)
        {
            if (run.NowMs < _deadline)
            {
                if (!job.MillUntilEmpty || frame == null || run.NowMs < _nextBasketProbe) return StepResult.Continue;
                _nextBasketProbe = run.NowMs + 400;
                // A basket only wakes normal two-frame verification. Never click on a template alone.
                if (!game.MillReady(frame)) return StepResult.Continue;
            }
            Next(Phase.Enter, run, 30000);
        }
        if (_phase == Phase.RefreshQuality && run.NowMs > _deadline && !_refreshRetry)
        {
            _refreshRetry = true;
            _order.ResetEvidence();
            _deadline = run.NowMs + 5000;
            run.Status("mill.recheck");
        }
        if (run.NowMs > _deadline)
        {
            if (_hatch && _phase == Phase.Select) return SkipEgg(run, false);
            if (_hatch && _pass == NestPass.Fill && _phase == Phase.Inspect)
                return Finish(run, "hatch.scrollFailed");
            if (_phase == Phase.Measure) return SavePlan(run);
            if (_hatch && _phase is Phase.Enter or Phase.Inspect or Phase.SettleQueue)
                return Finish(run, "home.timeout");
            if (_phase == Phase.RefreshQuality)
                return StopMill(run, "mill.refreshFailed");
            if (!_hatch && _phase == Phase.Enter && _retriedOrder == _order.Completed)
                return StopMill(run, "mill.findTimeout");
            if (!_hatch && _retriedOrder != _order.Completed && _phase is Phase.Select or Phase.Quality or Phase.Quantity)
            {
                _retriedOrder = _order.Completed;
                Recheck();
                Next(Phase.Enter, run);
                run.Status("mill.recheck");
                return StepResult.Continue;
            }
            if (!_hatch && _phase is Phase.Inspect or Phase.Select or Phase.Quality or Phase.Quantity)
                return StopMill(run, _phase switch
                {
                    Phase.Inspect => "mill.findTimeout",
                    Phase.Select => "mill.selectTimeout",
                    Phase.Quality => "mill.qualityTimeout",
                    _ => "mill.quantityTimeout"
                });
            if (!_hatch && _phase == Phase.Verify && _lastFree == _idle)
                return StopMill(run, "home.noChange");
            if (!_hatch && _phase == Phase.Result && _lastFree == _idle && !_closing)
                return Finish(run, "home.claimPending");
            return run.Unavailable("home.timeout", $"NO.{_number} / {_phase} / {run.Live.Page} / {run.Live.Overlay} / {run.Live.Status}");
        }
        var previousPageMs = run.Live.PageMs;
        var scene = await game.ObserveAsync(frame, run, cancel, awaitingReward: !_hatch && _phase == Phase.Result,
            homeTarget: Label, pendingCard: _phase == Phase.Card, pendingHatchResult: _hatch && _phase == Phase.Result,
            readEgg: _hatch && (_phase == Phase.Select || _phase == Phase.Card && _retryAt != 0 && run.NowMs >= _retryAt),
            insideMill: !_hatch && _phase is not (Phase.Search or Phase.Return or Phase.Leave),
            insideHatch: _hatch && _phase is not (Phase.Search or Phase.Return or Phase.Leave),
            millLocal: job.MillUntilEmpty && ((_deadline - run.NowMs > 6000 && _phase is Phase.Enter or Phase.Inspect or Phase.Select or Phase.Quality or Phase.Quantity) ||
                _phase == Phase.RefreshQuality && !_refreshRetry))
            .ConfigureAwait(false);
        // A settle delay yields no scene and no new observation.
        if (scene == null && run.Live.PageMs != previousPageMs) _maximum.Reset();
        if (game.BlockedReason is { } blocked) return run.Unavailable(blocked);
        if (_phase == Phase.Card && (run.Live.Status is "hatch.cardWatching" or "session.needsReview" or "hatch.recheck" ||
            scene?.CardReview == "matched" || scene?.Hits.Keys.Any(k => k is "danger" or "cardPrompt" or "confirmCard") == true))
            _retryAt = 0;
        if (scene == null && run.Live.Status is "mill.recheck" or "hatch.recheck")
        {
            _lastFree = -1;
            _sample = null;
        }
        if (_continuity != game.Discontinuity || scene != null && scene.FrameId < _lastObservation)
        {
            _continuity = game.Discontinuity;
            _lastObservation = -1;
            if (_phase is not (Phase.Search or Phase.Return))
            {
                Recheck();
                if (scene != null) _deadline = run.NowMs + 9000;
            }
        }
        if (scene == null || scene.FrameId == _lastObservation) return StepResult.Continue;
        _lastObservation = scene.FrameId;
        bool Has(string key) => scene.Hits.ContainsKey(key);
        if (!_hatch && !job.MillUntilEmpty && job.Building == 0 && _phase == Phase.Search && scene.Page == Label && scene.Overlay == null) Next(Phase.Enter, run);
        if (_phase == Phase.Return)
        {
            var back = game.Navigation.Go(game, scene, returnPage, run);
            if (back == NavigationState.Waiting) return StepResult.Continue;
            if (_buildings == 0) return run.Unavailable("home.missing");
            if (back == NavigationState.Unavailable) return run.Unavailable("nav.unavailable");
            if (_hatch && _pass == NestPass.Final && _measuredPlans.Count > 0)
            {
                if (!_partial && job.Building == 0 && (_targets == null || _surveyTargets))
                    schedule.Index = schedule.Index with { Scanned = DateTimeOffset.UtcNow, Nests = _measuredPlans.Values.OrderBy(p => p.Number).ToArray() };
                var plans = _partial ? _measuredPlans.Values.ToArray() : Plans;
                if ((job.AutoVisit ? HomeSchedule.NextCompletion(plans) : plans.MinBy(p => p.Visit)) is { } next)
                {
                    var visit = job.AutoVisit ? next.Ends ?? next.Visit : next.Visit;
                    run.Submit(HomeHub.Spec, OutputField.Visit, visit);
                    if (next.Ends == null) run.Warn("hatch.unknown");
                    if (next.Ends is { } end)
                    {
                        run.Submit(HomeHub.Spec, OutputField.Completion, end);
                        run.Submit(HomeHub.Spec, OutputField.Remaining, Math.Max(0, (int)Math.Ceiling((end - DateTimeOffset.UtcNow).TotalSeconds)));
                    }
                }
                if (job.Loop && !_partial) return Sleep(run);
            }
            if (_partial) run.Warn("home.partial");
            return _partial ? StepResult.Partial : StepResult.Done;
        }
        if (_phase is Phase.Search or Phase.Leave)
        {
            var state = game.Navigation.Go(game, scene, "ap.buildings", run);
            if (state == NavigationState.Unavailable) return run.Unavailable("nav.unavailable");
            if (state != NavigationState.Ready) return StepResult.Continue;
            if (_phase == Phase.Leave) Next(Phase.Search, run, 90000);
            return Search(scene, run);
        }
        var previous = _sample;
        _sample = null;
        bool Retry(string key, int settle = 1000)
        {
            if (_retryAt == 0 || run.NowMs < _retryAt || !game.Click(run, scene, key, settle)) return false;
            _retryAt = 0;
            _lastFree = -1;
            return true;
        }
        if (_phase == Phase.Enter && _entry != null && scene is { Page: "ap.buildings", Overlay: null })
            Retry(_entry);
        if (_phase == Phase.Card && scene.Overlay == "ap.cost")
        {
            if (!game.Click(run, scene, "confirmCard", 1100)) return run.Unavailable("hatch.cardMissing");
            Next(Phase.Verify, run);
            _retryAt = 0;
            return StepResult.Continue;
        }
        if (_phase == Phase.Result && (_hatch ? scene.HatchResult : scene.Overlay == "ap.settlement"))
        {
            string close = _hatch ? "resultClose" : "dismiss";
            _lastFree = -1;
            if (_closing) Retry(close, 1150);
            else if (game.Click(run, scene, close, 1150))
            {
                _closing = true;
                _retryAt = run.NowMs + 2200;
            }
            return StepResult.Continue;
        }
        if (scene.Page != Label || scene.Overlay != null || !_hatch && Has("danger"))
        {
            _maximum.Reset();
            if (_phase is Phase.Card or Phase.Verify) _retryAt = 0;
            _lastFree = -1;
            return StepResult.Continue;
        }
        _entry = null;
        int free = scene.HomeFreeSlots;
        int amount = !_hatch && _phase is Phase.Select or Phase.Quality or Phase.Quantity or Phase.Verify
            ? scene.HomeAmount() : 0;
        string? quality = Has("qualityLow") == Has("qualityHigh") ? null : Has("qualityLow") ? "qualityLow" : "qualityHigh";
        bool SelectedRecipe() => Has("selectedRecipe" + Recipe) &&
            !Enumerable.Range(0, 7).Any(i => i != Recipe && (Has("product" + i) || Has("selectedRecipe" + i)));
        string? detail = _hatch && _phase is Phase.Select or Phase.Card
            ? scene.Hits.Keys.FirstOrDefault(k => k.StartsWith("eggDetail.", StringComparison.Ordinal)) : null;
        bool SelectedEgg() => Has("egg" + _egg) && Has("selectedEgg" + _egg) &&
            !Has("activeEgg" + _egg) && !Has("waitingEgg" + _egg) && Has("duration") && Has("incubate") &&
            Has("eggAllowed") && !Has("eggProtected") && detail != null && OnEggPage(scene);
        bool StableBatch()
        {
            _sample = (_hatch ? _egg : Recipe, amount, _hatch ? detail : quality);
            return previous == _sample;
        }
        if (free < 0)
        {
            _maximum.Reset();
            _lastFree = -1;
            return StepResult.Continue;
        }
        if (_phase is Phase.Enter or Phase.Verify or Phase.Card or Phase.Result or Phase.SettleQueue ||
            job.MillUntilEmpty && _phase == Phase.Inspect && _order.Current == null)
        {
            if (_lastFree != free)
            {
                _lastFree = free;
                return StepResult.Continue;
            }
        }
        if (_phase is Phase.Verify or Phase.Card or Phase.Result)
        {
            bool collecting = _phase == Phase.Result;
            if (free != _idle || !collecting && !_hatch && Has("readySlot")) _retryAt = 0;
            if (collecting && !_closing && free == _idle && Has("readySlot" + _basket))
                Retry("basket" + _basket, _hatch ? 5000 : 2000);
            // Only retry the start button on two fresh matching views. Card confirmation is one-shot.
            if (!collecting && _retryAt != 0 && run.NowMs >= _retryAt)
            {
                if (_phase == Phase.Card && detail == _submittedEgg && SelectedEgg() && StableBatch())
                    Retry("incubate");
                if (!_hatch && amount > 0 && amount == _expected && quality != null && quality == _originalQuality &&
                    SelectedRecipe() && Has("product" + Recipe) && !Has("dimmed" + Recipe) &&
                    !Has("shortage") && Has("produce") && StableBatch())
                    Retry("produce");
            }
            if (collecting)
            {
                if (free <= _idle || _hatch && free != _idle + 1) return StepResult.Continue;
                _claims++;
                if (!_hatch)
                {
                    _queue.Collected();
                    run.Stage("home.collected");
                }
            }
            else if (free != _idle - 1) return StepResult.Continue;
            else if (_hatch)
            {
                _submits++;
                ResumeEggList();
            }
            else
            {
                _retriedOrder = -1;
                _queue.Add(_pendingBatch!.BatchSeconds(), DateTimeOffset.UtcNow);
                _pendingBatch = null;
                _submits++;
                _probeMinimum = _tailBatch = false;
                run.Stage("recipe." + Recipe);
                run.Stage(run.Live with { CompletedActions = ++_completed, Status = "home.scheduled" }, $"actions={_completed}");
                if (_originalQuality != null)
                {
                    _qualityClicks = 0;
                    Next(Phase.RefreshQuality, run);
                    run.Status("mill.refresh");
                    return StepResult.Continue;
                }
            }
            Next(Phase.Inspect, run);
        }
        if (_phase == Phase.RefreshQuality)
        {
            if (_qualityClicks == 0 && CheckGray(scene, run)) return StepResult.Continue;
            if (!SelectedRecipe() || quality == null || !MillOrder.CanRefresh(_qualityClicks, quality == _originalQuality))
                return StepResult.Continue;
            if (_qualityClicks < 2)
            {
                if (game.Click(run, scene, quality, job.MillUntilEmpty ? 400 : 1000))
                {
                    _qualityClicks++;
                    if (job.MillUntilEmpty) _deadline = run.NowMs + (_refreshRetry ? 5000 : 3500);
                }
                return StepResult.Continue;
            }
            run.Stage("mill.refreshed");
            if (_probeMinimum && !Has("readySlot") && free == _idle)
            {
                if (!game.Click(run, scene, "minimum", 480)) return StepResult.Continue;
                _expected = 1;
                Next(Phase.Quantity, run);
                return StepResult.Continue;
            }
            Next(Phase.Inspect, run);
            return StepResult.Continue;
        }
        if (_phase == Phase.Enter)
        {
            if (!_hatch && _number > 0 && _scrolls > 0)
                schedule.Index = schedule.Index with { Mill = _number, MillScroll = _scrolls - 1, MillChecked = DateTimeOffset.UtcNow };
            if (_hatch && _pass == NestPass.Collect && _targets != null && Plans.FirstOrDefault(p => p.Number == _number) is { } plan)
            {
                int done = Enumerable.Range(0, 4).Count(i => Has("readySlot" + i));
                if (!HomeSchedule.Matches(plan, 4 - free, done, scene.QueueSeconds(done), DateTimeOffset.UtcNow))
                    return job.Building > 0 || _partial ? Finish(run, "home.incompleteScan") : Rescan(run, true);
            }
            Next(Phase.Inspect, run);
        }
        if (_phase == Phase.SettleQueue)
        {
            if (free != _idle || Has("readySlot")) return RecheckNest(run);
            if (run.NowMs < _settleUntil) return StepResult.Continue;
            if (free < 4 && !Has("eggTop") && run.NowMs < _deadline - 2000 && scene.Hits.TryGetValue("eggGrid", out var grid))
            {
                game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: 2400), 1000);
                return StepResult.Continue;
            }
            return StartMeasurement(scene, run, free);
        }
        if (_phase == Phase.Measure) return Measure(scene, run, free);
        if (_phase == Phase.Inspect)
        {
            if (job.MillUntilEmpty)
                run.Update(run.Live with { MillProgress = new(_order.Current, _order.Completed, job.Recipes!.Length, 4 - free) });
            if (_monitoring && free == _idle && !Has("readySlot")) return WaitForProduction(run);
            _monitoring = false;
            _idle = free;
            if (_hatch && _pass == NestPass.Fill)
                return free == 0 || _submits >= 4 ? Finish(run) : InspectEggs(scene, run);
            if (Has("readySlot"))
            {
                if (!job.MillUntilEmpty && _claims >= 4) return Finish(run, "home.claimPending");
                for (int i = 0; i < 4; i++)
                {
                    if (!Has("readySlot" + i)) continue;
                    if (!game.Click(run, scene, "basket" + i, _hatch ? 5000 : 2000)) return StepResult.Continue;
                    _basket = i;
                    _closing = false;
                    Next(Phase.Result, run, 16000);
                    _retryAt = run.NowMs + (_hatch ? 6500 : 3500);
                    return StepResult.Continue;
                }
                return StepResult.Continue;
            }
            if (_hatch) return _pass == NestPass.Collect ? Finish(run) : SettleQueue(run);
            if (_queue.NeedsReading) _queue.Observe(free, scene.QueueSeconds(), DateTimeOffset.UtcNow);
            if (job.MillUntilEmpty && (free == 0 || _order.Current == null))
            {
                armVisit(_number, _queue.End, _queue.Estimated);
                return Finish(run);
            }
            if (_order.Current == null)
                return job.Loop && free < 4 ? WaitForProduction(run) : Finish(run);
            if (CheckGray(scene, run)) return StepResult.Continue;
            if (job.Loop && (free == 0 || _submits >= 4)) return WaitForProduction(run);
            if (free == 0 || !job.MillUntilEmpty && _submits >= 4) return Finish(run);
            if (!game.Click(run, scene, "recipe" + Recipe, 600)) return StepResult.Continue;
            _probeMinimum = _tailBatch = false;
            _shortageFrame = null;
            Next(Phase.Select, run);
            return StepResult.Continue;
        }
        if (free != _idle || !_hatch && Has("readySlot"))
        {
            if (_hatch) return RecheckNest(run);
            Next(Phase.Enter, run);
            return StepResult.Continue;
        }
        if (_hatch)
        {
            bool queued = Has("activeEgg" + _egg) || Has("waitingEgg" + _egg);
            bool selected = Has("selectedEgg" + _egg) && OnEggPage(scene);
            // The highlight can move before the detail panel finishes fading in.
            if (!selected) _selectedSince = 0;
            else if (_selectedSince == 0) _selectedSince = run.NowMs;
            bool settled = selected && run.NowMs - _selectedSince >= 600;
            bool protect = settled && Has("eggProtected");
            var decision = EggSelection.Choose(queued, selected, protect, settled && SelectedEgg() && StableBatch(),
                _retryAt != 0 && run.NowMs >= _retryAt, run.NowMs >= _deadline - 4000);
            switch (decision)
            {
                case EggSelection.Decision.Skip: return SkipEgg(run, queued || protect);
                case EggSelection.Decision.Retry:
                    if (OnEggPage(scene)) Retry("egg" + _egg);
                    return StepResult.Continue;
                case EggSelection.Decision.Start: break;
                default: return StepResult.Continue;
            }
        }
        else
        {
            bool selected = SelectedRecipe();
            bool canUseTime = job.Quantity == 0 && !_tailBatch && !_probeMinimum && free > 0 && selected &&
                quality != null && Has("produce") && !Has("shortage") && !Has("dimmed" + Recipe);
            int seconds = canUseTime ? scene.BatchSeconds() : 0;
            bool missingAfterMax = _phase == Phase.Quantity && canUseTime && amount == 0 && quality == _maximumQuality && scene.AmountMissing;
            if (!missingAfterMax) _maximum.Reset();
            void BeginMaximum()
            {
                if (seconds <= 0) return;
                _maximumQuality = quality;
                _maximum.Begin(scene.FrameId, amount, seconds);
            }
            if (CheckGray(scene, run)) return StepResult.Continue;
            if (!selected)
            {
                if (_phase == Phase.Select) Retry("recipe" + Recipe);
                return StepResult.Continue;
            }
            if (job.Recipes != null)
            {
                if (quality == null) return StepResult.Continue;
                if (Has("qualityHigh") != job.PreferHighQuality)
                {
                    if (_phase == Phase.Select && game.Click(run, scene, quality, 600))
                        Next(Phase.Quality, run);
                    else if (_phase == Phase.Quality) Retry(quality);
                    return StepResult.Continue;
                }
            }
            if (_probeMinimum && amount != 1)
            {
                Retry("minimum");
                return StepResult.Continue;
            }
            if (Has("shortage"))
            {
                if (!job.MillUntilEmpty || _tailBatch) return StopMill(run, "home.shortage");
                if (!_probeMinimum)
                {
                    _originalQuality = Has("qualityLow") ? "qualityLow" : "qualityHigh";
                    _qualityClicks = 0;
                    _probeTail = job.Quantity == 0 || _phase == Phase.Quantity && _expected > 1;
                    _probeMinimum = true;
                    Next(Phase.RefreshQuality, run);
                    run.Status("mill.refresh");
                    return StepResult.Continue;
                }
                // Only red stock at one unit after a refresh proves exhaustion when all cards look alike.
                _shortageFrame ??= scene.FrameId;
                if (_shortageFrame != scene.FrameId)
                {
                    _order.Advance();
                    run.Stage("mill.exhausted");
                    Next(Phase.Inspect, run);
                }
                return StepResult.Continue;
            }
            if (_probeMinimum)
            {
                _shortageFrame = null;
                if (_probeTail) return SelectTail(scene, run);
                _probeMinimum = false;
            }
            if (_phase is Phase.Select or Phase.Quality)
            {
                if (job.Quantity == 0 && amount <= 0) return StepResult.Continue;
                if (!game.Click(run, scene, job.Quantity == 0 ? "maximum" : "minimum", 480)) return StepResult.Continue;
                _expected = job.Quantity == 0 ? amount : 1;
                Next(Phase.Quantity, run);
                BeginMaximum();
                return StepResult.Continue;
            }
            bool confirmedByTime = false;
            if (_tailBatch || job.Quantity == 0)
            {
                if (amount <= 0)
                {
                    if (!missingAfterMax || !_maximum.Confirm(scene.FrameId, seconds)) return StepResult.Continue;
                    run.Stage("home.maxDuration", $"mill NO.{_number} recipe={Recipe} seconds={seconds}");
                    confirmedByTime = true;
                }
                else if (amount == _expected && _retryAt != 0)
                {
                    if (Retry("maximum")) BeginMaximum();
                    return StepResult.Continue;
                }
                if (job.Quantity > 0 && amount > job.Quantity) return StepResult.Continue;
            }
            else if (amount != _expected)
            {
                if (_expected == 1) Retry("minimum");
                else if (amount == _expected - 1 && StableBatch())
                {
                    if (Retry("plus")) _sample = null;
                    else if (job.MillUntilEmpty && _retryAt == 0 && run.NowMs >= _deadline - 4500)
                        return SelectTail(scene, run);
                }
                return StepResult.Continue;
            }
            else if (_expected < job.Quantity)
            {
                if (!game.Click(run, scene, "plus", 330)) return StepResult.Continue;
                _expected++;
                Next(Phase.Quantity, run);
                return StepResult.Continue;
            }
            if (!Has("produce") || !confirmedByTime && !StableBatch()) return StepResult.Continue;
        }
        if (!game.Click(run, scene, _hatch ? "incubate" : "produce", 900)) return StepResult.Continue;
        if (_hatch) _submittedEgg = detail;
        else
        {
            _pendingBatch = scene;
            _expected = amount;
            _originalQuality = quality;
        }
        Next(_hatch ? Phase.Card : Phase.Verify, run);
        _retryAt = run.NowMs + 4000;
        return StepResult.Continue;
    }

    private StepResult SelectTail(Scene scene, RunContext run)
    {
        if (game.Click(run, scene, "maximum", 480))
        {
            _probeMinimum = false;
            _tailBatch = true;
            _expected = scene.HomeAmount();
            Next(Phase.Quantity, run);
        }
        return StepResult.Continue;
    }

    private bool CheckGray(Scene scene, RunContext run)
    {
        int recipe = Recipe;
        bool gray = scene.Hits.ContainsKey("dimmed" + recipe);
        if (_order.ConfirmGray(scene.FrameId, gray))
        {
            run.Stage("recipe." + recipe);
            run.Stage("home.dimmed");
            Next(Phase.Inspect, run);
        }
        return gray;
    }

    private StepResult StopMill(RunContext run, string reason)
    {
        if (_order.Current is int recipe) run.Stage("recipe." + recipe);
        return Finish(run, reason);
    }

    private StepResult WaitForProduction(RunContext run)
    {
        _claims = _submits = _nestRechecks = 0;
        _monitoring = job.IntervalSec == 0 && _idle < 4;
        _nextBasketProbe = run.NowMs + 400;
        run.Status(job.MillUntilEmpty && _order.Current == null ? "mill.draining" : "mill.monitor");
        Next(Phase.Wait, run, job.IntervalSec == 0 ? 3000 : job.IntervalSec * 1000);
        return StepResult.Continue;
    }

    private StepResult Search(Scene scene, RunContext run)
    {
        if (_scrolls == 0 && !scene.Hits.ContainsKey("buildingTop"))
        {
            if (_topAttempts >= 4)
                return run.Unavailable("home.topMissing", string.Join(',', scene.Hits.Keys.Where(k => k.StartsWith("row.", StringComparison.Ordinal))));
            game.Act(run, scene, new(InputKind.Scroll, From: scene.Hits["buildingList"].Center, Value: 2400), 1100);
            _topAttempts++;
            return StepResult.Continue;
        }
        _topAttempts = 0;
        if (HomeBuildings.Lost(scene))
        {
            if (_jump.Retry(game, scene, run, true, ref _scrolls, ref _lastBottom)) return StepResult.Continue;
            return run.Unavailable("home.incompleteScan");
        }
        if (_scrolls == 0) _scrolls = 1;
        int target = _targets?[_buildings] ?? 0;
        string cell = "cell." + target;
        if (target > 0 && _scrolls == 1 && !scene.Hits.ContainsKey(cell) && !scene.Hits.ContainsKey(job.Plugin + "." + target))
        {
            int steps = _hatch && _pass != NestPass.Collect ? _nests[target].Scroll :
                _surveyTargets ? buildings.Scroll(job.Plugin, target) :
                _hatch ? Plans.FirstOrDefault(p => p.Number == target)?.Scroll ?? 0 : schedule.Index.MillScroll;
            if (_jump.Start(game, scene, run, target, steps))
            {
                _scrolls += steps;
                return StepResult.Continue;
            }
        }
        foreach (var group in scene.Hits.Where(h => h.Key.StartsWith(job.Plugin + ".", StringComparison.Ordinal) ||
            target > 0 && h.Key == cell).GroupBy(h => h.Value))
        {
            if (group.Any(h => _visited.Contains(h.Key))) continue;
            _number = group.Select(h => int.TryParse(h.Key[(h.Key.IndexOf('.') + 1)..], out int n) ? n : 0).FirstOrDefault(n => n > 0);
            if (_number == 0 && (_hatch || job.MillUntilEmpty)) continue;
            if (target > 0 && target != _number) continue;
            if (!game.Click(run, scene, group.First().Key, 1000)) return StepResult.Continue;
            _entry = group.First().Key;
            _jump.Found(buildings, schedule, job.Plugin, _number, _scrolls - 1);
            _visited.Add(job.Plugin + "." + _number);
            foreach (var hit in group) if (hit.Key != cell) _visited.Add(hit.Key);
            if (_hatch) run.Stage("hatch.enter", $"NO.{_number}");
            Next(Phase.Enter, run, _hatch ? 15000 : 9000);
            return StepResult.Continue;
        }
        _scanComplete = HomeBuildings.ReachedEnd(ref _lastBottom, HomeBuildings.Bottom(scene),
            game.BuildingRowMoved || scene.Hits.ContainsKey("shortRow"));
        if (_jump.Retry(game, scene, run, _scanComplete || _scrolls >= 36, ref _scrolls, ref _lastBottom))
        {
            _scanComplete = false;
            return StepResult.Continue;
        }
        if (_scanComplete || _scrolls >= 36)
        {
            if (target > 0 && job.Building == 0 && (!_hatch || _pass == NestPass.Collect && _buildings == 0)) return Rescan(run, false);
            if (_hatch && target > 0)
            {
                _number = target;
                return Finish(run, "home.incompleteScan");
            }
            if (_hatch && _pass == NestPass.Collect && _scanComplete && target == 0 && _nests.Count > 0)
            {
                NextNestPass(run, false);
                return StepResult.Continue;
            }
            if (!_scanComplete || target > 0)
            {
                run.Fail("home.incompleteScan");
                _partial = true;
            }
            Next(Phase.Return, run, 30000);
            return StepResult.Continue;
        }
        _scrolls++;
        _jump.Next(game, scene, run);
        return StepResult.Continue;
    }

    private StepResult Finish(RunContext run, string? reason = null)
    {
        if (reason != null)
        {
            run.Fail(reason, $"NO.{_number} / {_phase}");
            _partial = true;
            if (job.MillUntilEmpty && _queue.End > DateTimeOffset.UtcNow) armVisit(_number, _queue.End, _queue.Estimated);
        }
        _entry = null;
        _jump = default;
        // A failed initial claim must not be tried again in the final pass.
        if (_hatch && _pass == NestPass.Collect && reason == null) _nests[_number] = (_idle, _scrolls - 1);
        _claims = _submits = _nestRechecks = 0;
        if (_hatch && _pass == NestPass.Fill) ResumeEggList();
        run.Update(run.Live with { GoalIndex = ++_buildings, Status = reason ?? (job.MillUntilEmpty ? "mill.finished" : "home.checked") });
        _lastBottom = null;
        if (_targets != null) _scrolls = 0;
        if (_buildings == Count || _surveyTargets && _buildings == _targets?.Length) _scanComplete = true;
        bool last = _buildings >= (_targets?.Length ?? Count);
        if (_hatch && _pass != NestPass.Final && _nests.Count > 0 && (last || _eggsExhausted))
            NextNestPass(run, reason == null || _eggsExhausted);
        else Next(last ? Phase.Return : Phase.Leave, run, 30000);
        return StepResult.Continue;
    }

    public void Dispose() => game.Dispose();
}
