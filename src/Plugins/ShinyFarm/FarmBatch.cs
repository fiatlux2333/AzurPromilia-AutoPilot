using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Farm;

namespace Apap.Plugins.ShinyFarm;

/// <summary>
/// The farm task: the farm lines checked on the farm page for one map, run one after another. A round
/// is over when its last line is. The task loops on its own when the job names more than one round:
/// the first line that had something to do is where the interval before the next round counts from.
/// Zero rounds loops without an end.
/// A line that gives up is named in the log and the batch goes on with the next one: the batch is
/// partial when another line ran or a fault was deferred to the next round.
/// </summary>
public sealed class FarmBatch(IReadOnlyList<Route> lines, Func<GameSession> session, RunJournal journal, FarmShots shots,
    AtlasInfo atlas, Func<GameSession, Route, int, GroundTravel, SweepCircuit?, IActivity> station,
    StationCooldowns cooldowns, Action<WorldPoint, long> onCleared, LineFaults? faults = null) : IActivity
{
    public const string Id = "farm_shiny";
    public static readonly PluginSpec Spec = new(Id, "task.farm_shiny", "1.0.0", ["lines", "rounds", "intervalSec", "resume", "party", "farmSettings"]);

    /// <summary>A farm task names the lines it runs. They are resolved and checked before the task starts.</summary>
    public static bool Accepts(Job job) => BattlePlan.Valid(job.FarmSettings) && job.Lines is { Length: > 0 and <= 256 } named &&
        named.Distinct(StringComparer.Ordinal).Count() == named.Length && named.All(id => !string.IsNullOrWhiteSpace(id)) &&
        job.Party?.Pull is null or >= 0 and <= 3 && job.Party?.Entry is null or >= 0 and <= 3 &&
        job.Party?.Main is null or >= 1 and <= 3;

    // Lines held for a found special kibo are left out. Their engines are never built.
    private readonly IReadOnlySet<string> _held = journal.OpenLines(Id);
    private bool Held(Route line) => faults?.Excluded(line.Id) == true ||
        line.FindAction != "off" && _held.Contains(line.Id);
    private long? _finishedFrame;
    private bool _opening;
    private bool Restarting => _restarts > 0 || _flightRetries > 0;
    public bool RouteBoundary => _line == null && !_opening && !Restarting && _index >= 0;
    private readonly string[] _versions = lines.Select(line => line.ContentKey()).ToArray();
    private FarmLine? _line;
    private (WorldPoint Pin, int Slots)? _healing;
    private int _index = -1, _goals, _finished, _restarts;
    private int _flightRetries, _skipStations, _furthest;
    private string? _partialReason;
    private bool _gaveUp, _worked, _departed;

    public string Label => LineLabel(lines);
    public static string LineLabel(IReadOnlyList<Route> lines) => lines.Count <= 3 ? string.Join(" · ", lines.Select(line => line.Name))
        : string.Join(" · ", lines.Take(2).Select(line => line.Name)) + " · +" + (lines.Count - 2);
    public string MapId => lines[0].MapId;
    // A line handles its own blocked points, so a batch is never started over as a whole.
    public int RetryLimit => 0;
    /// <summary>Goals of the lines that are not held. A round in which every line is held has nothing to do.</summary>
    public int Count => lines.Where(line => !Held(line)).Sum(FarmLine.Goals);

    private string LineDetail(int index) => $"line={lines[index].Id} index={index + 1}/{lines.Count} name={lines[index].Name}";

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        var line = _line;
        if (line == null)
        {
            int next = Restarting || _opening ? _index : _index + 1;
            while (next < lines.Count && Held(lines[next]))
            {
                if (faults?.Excluded(lines[next].Id) != true) run.Stage("farmShiny.avoided", LineDetail(next));
                next++;
            }
            if (next >= lines.Count)
            {
                if (!_gaveUp) return StepResult.Done;
                return _worked || faults?.ContinueAfterPartial(run.Id) == true ? StepResult.Partial : StepResult.Unavailable;
            }
            if (_finishedFrame is { } previous && (frame == null || frame.Sequence == previous))
                return StepResult.Continue;
            _index = next;
            // Each line counts its goals from where the lines before it stopped.
            if (!Restarting && !_opening) _goals += _finished;
            // Session/line construction can also throw. Retry the same index
            // without counting the preceding line's progress a second time.
            _opening = faults != null;
            run.Update(new(GoalIndex: _goals, CompletedActions: run.Live.CompletedActions, ActiveLine: lines[next].Id));
            run.Stage("farmShiny.lineStart", $"map={MapId} offset={_goals} {LineDetail(next)}");
            var game = session();
            bool last = run.LastInBatch && !lines.Skip(next + 1).Any(l => !Held(l));
            try { line = _line = new FarmLine(lines[next], _versions[next], game, journal, shots, atlas, station, cooldowns, onCleared, _goals, _healing, last, _skipStations); }
            catch { game.Dispose(); throw; }
            _opening = false;
            _healing = null;
        }
        var result = await line.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
        _departed |= line.Departed;
        if (line.RetryFromStart || line.FlightFailed)
        {
            cancel.ThrowIfCancellationRequested();
            bool retry = line.FlightFailed
                ? lines[_index].Points[0].Teleport.HasValue && _flightRetries < 2
                : _restarts < 3;
            if (retry)
            {
                if (line.FlightFailed)
                {
                    _flightRetries++;
                    _partialReason ??= line.PartialReason;
                    _skipStations = Math.Max(_skipStations, line.SkipStations);
                    _furthest = Math.Max(_furthest, line.Reached);
                    run.Stage("farmShiny.retryFlight", $"retry={_flightRetries}/2 reason={run.FailureReason} " +
                        $"reached={_furthest} skipStations={_skipStations} {LineDetail(_index)}");
                }
                else
                {
                    _restarts++;
                    _healing = line.HealingRetry;
                    run.Stage(_healing == null ? "farm.retryStart" : "farm.retryHeal", $"retry={_restarts} {LineDetail(_index)}");
                }
                _finishedFrame = frame?.Sequence;
                line.Finish("retry");
                line.Dispose();
                _line = null;
                return StepResult.Continue;
            }
            if (!line.FlightFailed) result = run.Unavailable("farm.deathLimit");
            run.Warn("farmShiny.lineFailed");
        }
        if (result is StepResult.Continue or StepResult.Review) return result;
        if (result == StepResult.Unavailable && line.CombatStalled && TrySkipFaultedLine(run, frame?.Sequence ?? -1))
            return StepResult.Continue;
        if (_partialReason != null && result == StepResult.Done && !line.FindSaved)
        {
            run.Fail(_partialReason);
            result = StepResult.Partial;
        }
        if (result == StepResult.Done) faults?.Succeeded(lines[_index].Id);
        FinishLine(run, frame?.Sequence, result);
        return StepResult.Continue;
    }

    public bool TrySkipFaultedLine(RunContext run, long sequence)
    {
        if (faults == null || _line == null && !_opening) return false;
        int streak = faults.Skip(lines[_index].Id, run.Id);
        string key = faults.Excluded(lines[_index].Id) ? "farmShiny.lineExcluded" : "farmShiny.lineFault";
        string limit = faults.IgnoreErrors ? " ignoreErrors=true" : $"/{LineFaults.Limit}";
        run.Warn(key);
        run.Stage(key, $"streak={streak}{limit} reason={run.FailureReason} {LineDetail(_index)}");
        FinishLine(run, sequence, StepResult.Unavailable);
        return true;
    }

    private void FinishLine(RunContext run, long? sequence, StepResult result)
    {
        var line = _line;
        _opening = false;
        _healing = null;
        _partialReason = null;
        int reached = line?.Reached ?? 0;
        int count = line?.Count ?? FarmLine.Goals(lines[_index]);
        if (result is not (StepResult.Done or StepResult.Partial))
            run.Stage("farmShiny.lineFailed", $"result={result} reached={reached}/{count} {LineDetail(_index)}");
        _restarts = _flightRetries = _skipStations = 0;
        _finishedFrame = sequence;
        // A line that gave up counts the goals it dealt with, not the ones it never flew to.
        _finished = result == StepResult.Done && line is { FindSaved: false } ? count : Math.Max(_furthest, reached);
        _furthest = 0;
        if (run.Live.GoalIndex != _goals + _finished)
            run.Update(run.Live with { GoalIndex = _goals + _finished });
        // A line that had goals ran. The first of them starts the interval before the next round.
        _departed |= line?.Departed == true;
        if (_departed) run.PartEnded();
        // A line that gave up leaves the batch partial when another line ran, and unavailable when none did.
        _gaveUp |= result != StepResult.Done;
        _worked |= count > 0 && (result == StepResult.Done || _departed);
        _departed = false;
        _line = null;
        if (line == null) return;
        try { line.Finish(result == StepResult.Done ? "done" : result == StepResult.Partial ? "partial" : "failed"); }
        finally { line.Dispose(); }
    }

    public void Reset(long releasedAt)
    {
        _line?.Reset(releasedAt);
    }

    public void Resume(long releasedAt) => _line?.Resume(releasedAt);

    public void Dispose()
    {
        _line?.Dispose();
        _line = null;
    }
}
