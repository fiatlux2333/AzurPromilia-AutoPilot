using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

public sealed partial class HomeTask
{
    private EggPage? _eggPage, _observedPage;
    private long _selectedSince;
    private int _topY, _nestRechecks;
    private bool _eggsExhausted, _uncertainEgg, _restoreEgg;
    private string? _submittedEgg;

    private void ResetEggList()
    {
        _egg = 0;
        _topY = 0;
        _eggPage = _observedPage = null;
        _eggsExhausted = _uncertainEgg = _restoreEgg = false;
        _submittedEgg = null;
    }

    private void ResumeEggList()
    {
        // A submitted egg moves to the front. Never offer it to another nest on an uncertain result.
        if (_submittedEgg != null && _eggPage != null) _egg++;
        _observedPage = null;
        _submittedEgg = null;
        _restoreEgg = _eggPage != null;
        _topY = 0;
    }

    private bool OnEggPage(Scene scene) => _eggPage is { } page &&
        scene.Hits.TryGetValue("eggRow0", out var row) && page.Matches(scene.Hits.GetValueOrDefault("eggThumb"), row.Center.Y);

    private StepResult SkipEgg(RunContext run, bool known)
    {
        run.Stage(known ? "hatch.skip" : "hatch.uncertain", $"NO.{_number} / {_egg + 1}");
        _uncertainEgg |= !known;
        _egg++;
        Next(Phase.Inspect, run);
        return StepResult.Continue;
    }

    private StepResult InspectEggs(Scene scene, RunContext run)
    {
        var hits = scene.Hits;
        if (!hits.TryGetValue("eggGrid", out var grid)) return StepResult.Continue;
        var thumb = hits.GetValueOrDefault("eggThumb");
        bool top = hits.ContainsKey("eggTop"), bottom = hits.ContainsKey("eggBottom");
        if (_eggPage == null && !top)
        {
            if (thumb.Height > 0 && (_topY == 0 || thumb.Y < _topY - 2))
            {
                _topY = thumb.Y;
                _deadline = run.NowMs + 9000;
            }
            game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: 2400), 1000);
            return StepResult.Continue;
        }
        if (hits.ContainsKey("eggGap")) return StepResult.Continue;
        int rows = scene.EggRows();
        if (rows is < 1 or > 5 || !hits.TryGetValue("eggRow0", out var first) || thumb.Height == 0 && !(top && bottom))
            return StepResult.Continue;

        var page = new EggPage(thumb, first.Center.Y, rows, bottom);
        if (bottom && !top && rows != 5) return StepResult.Continue;
        if (_observedPage is not { } observed || !observed.Matches(thumb, page.FirstY) ||
            observed.Rows != rows || observed.Bottom != bottom)
        {
            _observedPage = page;
            return StepResult.Continue;
        }
        if (_eggPage is { } previous && !previous.Matches(thumb, page.FirstY))
        {
            if (_restoreEgg)
            {
                // A reopened nest may start at the top. Scroll without re-reading checked eggs.
                int cell = EggSelection.ResumeCell(previous, page, _egg, grid.Height);
                if (cell < 0 || bottom && cell > rows * 5)
                {
                    ResetEggList();
                    return StepResult.Continue;
                }
                if (cell >= rows * 5 && !bottom)
                {
                    if (thumb.Y > _topY)
                    {
                        _topY = thumb.Y;
                        _deadline = run.NowMs + 9000;
                    }
                    _observedPage = null;
                    game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: -240), 1000);
                    return StepResult.Continue;
                }
                _egg = cell;
            }
            else
            {
                if (thumb.Y <= previous.Thumb.Y || thumb.Height == 0) return StepResult.Continue;
                _egg = 5 * page.Overlap(previous, grid.Height);
            }
            _deadline = run.NowMs + 9000;
        }
        _restoreEgg = false;
        _eggPage = page;
        while (_egg < rows * 5 && !hits.ContainsKey("egg" + _egg)) _egg++;
        if (_egg < rows * 5)
        {
            if (!game.Click(run, scene, "egg" + _egg, 600)) return StepResult.Continue;
            _selectedSince = 0;
            Next(Phase.Select, run);
            run.Status("hatch.selecting");
            return StepResult.Continue;
        }
        if (bottom)
        {
            _eggsExhausted = true;
            return Finish(run, _uncertainEgg ? "home.partial" : null);
        }
        _observedPage = null;
        game.Act(run, scene, new(InputKind.Scroll, From: grid.Center, Value: -240), 1000);
        return StepResult.Continue;
    }
}
