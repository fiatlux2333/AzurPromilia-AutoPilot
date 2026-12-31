using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed partial class HomeTask
{
    private bool _started, _scanComplete;
    private bool _surveyTargets;
    private DateTimeOffset _wake, _measured;
    private int[]? _targets;
    private int _number, _slot;
    private int[] _times = [], _eggs = [];
    private long _retryUntil, _settleUntil;
    private int _readingClicks;
    private NestPlan[] Plans => schedule.Index.Nests ?? [];
    private readonly Dictionary<int, NestPlan> _measuredPlans = [];
    private enum NestPass { Collect, Fill, Final }
    private NestPass _pass;
    private readonly Dictionary<int, (int Free, int Scroll)> _nests = [];

    private void StartNestVisit()
    {
        _pass = NestPass.Collect;
        _nests.Clear();
        ResetEggList();
    }

    private void NextNestPass(RunContext run, bool inside)
    {
        if (_targets == null) _surveyTargets = true;
        int open = inside ? _number : 0;
        _pass = _pass == NestPass.Collect && _nests.Values.Any(n => n.Free > 0) ? NestPass.Fill : NestPass.Final;
        _targets = EggSelection.PassTargets(_nests, _pass == NestPass.Fill, open);
        _visited.Clear();
        _buildings = _scrolls = 0;
        _lastBottom = null;
        _scanComplete = false;
        run.Stage(run.Live with { GoalIndex = 0, Status = _pass == NestPass.Fill ? "hatch.fill" : "hatch.final" },
            string.Join(',', _targets));
        if (_targets[0] == open)
        {
            _scrolls = _nests[_number].Scroll + 1;
            Next(Phase.Enter, run);
        }
        else Next(Phase.Leave, run, 30000);
    }

    private void BeginVisit(RunContext run)
    {
        var now = DateTimeOffset.UtcNow;
        bool initial = !_started;
        bool refresh = initial && job.Rescan;
        _started = true;
        _jump = default;
        _buildings = _scrolls = 0;
        _lastBottom = null;
        _scanComplete = _partial = false;
        _visited.Clear();
        _measuredPlans.Clear();
        if (_hatch) StartNestVisit();
        _targets = null;
        var index = schedule.Index;
        if (!_hatch && index.Mill > 0 && now - index.MillChecked < TimeSpan.FromHours(6))
            _targets = [index.Mill];
        if (_hatch && !refresh && Plans.Length > 0 && now - index.Scanned < TimeSpan.FromHours(6))
        {
            if (!initial && job.Loop && Plans.Min(p => p.Visit) > now) { Sleep(run); return; }
            _targets = initial ? Plans.Select(p => p.Number).ToArray() : HomeSchedule.Due(Plans, now);
            if (_targets.Length == 0) _targets = null;
        }
        _surveyTargets = false;
        if (initial && !refresh && buildings.Complete && index.BuildingsChecked >= (_hatch ? index.Scanned : index.MillChecked))
        {
            var numbers = buildings.Numbers(job.Plugin);
            _surveyTargets = numbers.Length > 0 && numbers.Length <= Count;
            _targets = _surveyTargets ? numbers : null;
        }
        if (job.Building > 0)
        {
            _targets = _hatch && job.VisitNests is { Length: > 0 } due ? due : [job.Building];
            _surveyTargets = true;
        }
        run.Update(run.Live with { GoalIndex = 0, Status = _targets == null ? "home.scanning" : "home.locating" });
        Next(Phase.Search, run, 90000);
    }

    private StepResult Sleep(RunContext run)
    {
        _wake = Plans.Min(p => p.Visit);
        var expiry = schedule.Index.Scanned.AddHours(6);
        if (_wake > expiry) _wake = expiry;
        _phase = Phase.Sleep;
        run.Status("hatch.sleep");
        return StepResult.Continue;
    }

    private StepResult Rescan(RunContext run, bool inside)
    {
        _jump = default;
        _surveyTargets = false;
        run.Stage("home.rescan");
        _scanComplete = false;
        _targets = null;
        _visited.Clear();
        _measuredPlans.Clear();
        if (_hatch) StartNestVisit();
        _buildings = _scrolls = 0;
        _lastBottom = null;
        Next(inside ? Phase.Leave : Phase.Search, run, 90000);
        return StepResult.Continue;
    }

    private StepResult SettleQueue(RunContext run)
    {
        _settleUntil = run.NowMs + 1000;
        Next(Phase.SettleQueue, run);
        run.Status("hatch.settling");
        return StepResult.Continue;
    }

    private StepResult RecheckNest(RunContext run)
    {
        if (++_nestRechecks > 4) return Finish(run, "home.partial");
        if (_pass == NestPass.Fill) ResumeEggList();
        Next(Phase.Inspect, run);
        return StepResult.Continue;
    }

    private StepResult StartMeasurement(Scene scene, RunContext run, int free)
    {
        _measured = DateTimeOffset.UtcNow;
        _times = new int[4 - free];
        if (_times.Length == 0) return SavePlan(run);
        _slot = -1;
        _readingClicks = 0;
        _retryUntil = run.NowMs + 1800;
        Next(Phase.Measure, run, 22000);
        run.Status("hatch.measuring");
        return Measure(scene, run, free);
    }

    private StepResult Measure(Scene scene, RunContext run, int free)
    {
        bool Has(string key) => scene.Hits.ContainsKey(key);
        if (free != _idle || Has("readySlot")) return RecheckNest(run);
        if (_slot < 0)
        {
            int clock = scene.QueueSeconds();
            var active = Has("eggTop") ? Enumerable.Range(0, 25).Where(i => Has("activeEgg" + i)).ToArray() : [];
            var waiting = Has("eggTop") ? Enumerable.Range(0, 25).Where(i => Has("waitingEgg" + i)).ToArray() : [];
            if ((clock == 0 || waiting.Length != _times.Length - 1) && run.NowMs < _retryUntil)
                return StepResult.Continue;
            _measured = DateTimeOffset.UtcNow;
            _times[0] = clock;
            _eggs = HomeSchedule.MeasurementOrder(_times.Length, active, waiting);
            _slot = clock > 0 ? 1 : 0;
            _retryUntil = run.NowMs + 3500;
            run.Stage("hatch.readings", $"NO.{_number} / {clock}s / {active.Length} + {waiting.Length} / {_times.Length}");
        }
        while (_slot < _times.Length)
        {
            int egg = _eggs[_slot];
            string badge = (_slot == 0 ? "activeEgg" : "waitingEgg") + egg;
            if (egg >= 0 && run.NowMs < _retryUntil)
            {
                if (!Has(badge)) return StepResult.Continue;
                if (_readingClicks == 0 || _readingClicks == 1 && !Has("selectedEgg" + egg) && run.NowMs >= _retryAt)
                {
                    if (game.Click(run, scene, badge, 1000))
                    {
                        _readingClicks++;
                        _retryAt = run.NowMs + 1600;
                    }
                    return StepResult.Continue;
                }
                if (!Has("selectedEgg" + egg) || Has("incubate")) return StepResult.Continue;
                int time = scene.BatchSeconds();
                if (time == 0) return StepResult.Continue;
                if (_slot == 0) _measured = DateTimeOffset.UtcNow;
                _times[_slot] = time;
            }
            _slot++;
            _readingClicks = 0;
            _retryUntil = run.NowMs + 3500;
        }
        return SavePlan(run);
    }

    private StepResult SavePlan(RunContext run)
    {
        var plan = HomeSchedule.Plan(_number, _times, _scrolls - 1, _measured, lead: job.AutoVisit ? 0 : 30);
        _measuredPlans[_number] = plan;
        // Publish the reading before arming this nest, even if a later one fails.
        schedule.Index = HomeSchedule.RecordNest(schedule.Index, plan);
        run.Stage(plan.Ends == null ? "hatch.unknown" : "hatch.planned",
            $"NO.{_number} / [{string.Join(", ", _times)}] s / {plan.Visit.ToLocalTime():MM-dd HH:mm}");
        if (job.AutoVisit)
            armVisit(_number, HomeSchedule.NestAlarm(plan, _claims > 0), plan.Ends == null);
        return Finish(run);
    }

}
