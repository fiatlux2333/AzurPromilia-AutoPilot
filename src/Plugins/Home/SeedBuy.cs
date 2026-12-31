using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.Home;

internal sealed class SeedBuy(GameSession game, HomeSchedule schedule) : IActivity
{
    private const int ForwardMs = 700, RightMs = 300;
    private enum Phase { Start, Enter, Arrive, Right, Interact, Open, Select, Maximum, Confirm, Reward, Close, Leave, Return }
    private Phase _phase;
    private long _deadline, _lastFrame = -1;
    private long _moveUntil;
    private bool _partial, _sold;
    private string? _cart;
    private long _retryAt;
    private int _repeats;
    private SeedSelection _selection;
    private SeedApproach _approach;
    private bool _reenter;
    private DateOnly _shopDay;
    public int Actions { get; private set; }
    public string Label => "seed.buy";
    public int Count => 1;
    public void Dispose() { }
    public void Reset(long releasedAt)
    {
        game.Reset();
        _approach.ResetArrival();
        if (_phase == Phase.Right) _phase = Phase.Interact;
        _deadline = 0;
        _sold = false;
    }

    private void Next(Phase phase, RunContext run)
    {
        if (_phase != phase)
        {
            _repeats = 0;
            _retryAt = run.NowMs + 3000;
        }
        _phase = phase;
        _deadline = run.NowMs + 15000;
        run.Status(phase switch
        {
            Phase.Enter => "seed.enter", >= Phase.Arrive and <= Phase.Open => "seed.approach",
            >= Phase.Close => "seed.return", _ => "seed.buy"
        });
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_phase == Phase.Start && schedule.Index.SeedDay == GameDay.Today)
        {
            run.Stage("seed.soldOut");
            return StepResult.Done;
        }
        if (_deadline == 0) Next(_phase, run);
        bool expired = run.NowMs >= _deadline;
        if (expired && _phase is not (Phase.Arrive or Phase.Return or Phase.Select or Phase.Maximum or Phase.Confirm))
            return run.Unavailable("seed.unconfirmed", _phase.ToString());
        if (run.NowMs >= _deadline + 3000 && _phase is Phase.Select or Phase.Maximum or Phase.Confirm)
            return run.Unavailable("seed.unconfirmed", $"{_phase} no current shop");
        if (run.NowMs < _moveUntil) return StepResult.Continue;
        var scene = await game.SeedShopAsync(frame, run, _phase is Phase.Arrive or Phase.Return, cancel).ConfigureAwait(false);
        if (_phase == Phase.Arrive && scene == null) _approach.ResetArrival();
        if (_phase is Phase.Arrive or Phase.Return)
        {
            if (scene == null && run.Live.Status == "session.loading") _deadline = run.NowMs + 15000;
            else if (expired) return run.Unavailable("seed.unconfirmed", _phase.ToString());
        }
        if (scene == null || scene.FrameId == _lastFrame || frame == null) return StepResult.Continue;
        _lastFrame = scene.FrameId;
        bool Has(string key) => scene.Hits.ContainsKey(key);
        bool Retry(int limit = 1)
        {
            if (run.NowMs < _retryAt || _repeats >= limit) return false;
            _repeats++;
            _retryAt = run.NowMs + 2500;
            return true;
        }
        string? Cart() => scene.Hits.Keys.FirstOrDefault(k => k.StartsWith("cart:", StringComparison.Ordinal));
        if (_phase == Phase.Start)
        {
            if (Has("shop")) Next(Phase.Select, run);
            else if (Has("homeInside") || Has("shopInteract")) Next(Phase.Arrive, run);
            else
            {
                var world = await game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
                if (game.BlockedReason is { } blocked) return run.Unavailable(blocked);
                if (world == null) return StepResult.Continue;
                if (game.Navigation.Go(game, world, "ap.world", run) != NavigationState.Ready) return StepResult.Continue;
                game.Key(run, world, "homestead", 500);
                Next(Phase.Enter, run);
            }
            return StepResult.Continue;
        }
        if (_phase is Phase.Select or Phase.Maximum or Phase.Confirm or Phase.Reward && Has("insufficient"))
        {
            run.Warn("seed.insufficient");
            _partial = true;
            Next(Phase.Close, run);
        }
        // A cleared cart can expose the next offer even if the reward vanished between captures.
        if (_phase == Phase.Reward && Has("shop") && (Has("soldOut") || Has("offer") && run.NowMs >= _retryAt))
            Next(Phase.Select, run);
        if (_phase is Phase.Select or Phase.Maximum or Phase.Confirm && Has("shop"))
        {
            if (Has("soldOut")) _phase = Phase.Select;
            else if (_phase != Phase.Select && GameDay.Today != _shopDay) return run.Unavailable("seed.unconfirmed");
            else if (expired && !Has("buy"))
            {
                run.Stage("seed.unconfirmed", $"{_phase} hits={string.Join(',', scene.Hits.Keys.Where(k => !k.StartsWith("cart:", StringComparison.Ordinal)))} actions={Actions}");
                run.Warn("seed.unconfirmed");
                _partial = true;
                Next(Phase.Close, run);
            }
            else if (_phase is Phase.Maximum or Phase.Confirm &&
                _selection.Retry(run.NowMs, _phase == Phase.Confirm, Has("offer"), Has("max"), Has("buy")) is { } hit)
            {
                game.Click(run, scene, hit, 600);
                _phase = hit == "offer" ? Phase.Maximum : Phase.Confirm;
                run.Stage("seed.recheck", $"{hit} attempt={_selection.Attempts}");
                return StepResult.Continue;
            }
        }
        switch (_phase)
        {
            case Phase.Enter:
                if (Has("homeInside") || game.Click(run, scene, "homeConfirm", 1000)) Next(Phase.Arrive, run);
                else if (run.NowMs >= _retryAt && _repeats == 0 &&
                    await game.ReadWorldAsync(frame, cancel).ConfigureAwait(false) is { } currentWorld && Retry())
                    game.Key(run, currentWorld, "homestead", 500);
                break;
            case Phase.Arrive:
            case Phase.Right:
            case Phase.Interact:
            case Phase.Open:
                if (Has("shop")) Next(Phase.Select, run);
                else if (_phase == Phase.Arrive && !_approach.Stable(frame.CapturedMs, Has("homeStable")))
                {
                    if (Has("homeConfirm") && Retry()) game.Click(run, scene, "homeConfirm", 1000);
                }
                else if (Has("shopInteract") && (_phase != Phase.Open || Retry()))
                {
                    game.Key(run, scene, "interact", 850);
                    if (_phase != Phase.Open) Next(Phase.Open, run);
                }
                else if (_phase == Phase.Arrive && Has("homeInside"))
                {
                    run.Stage("seed.approach", $"forward attempt={_approach.Reentries + 1}");
                    run.Send(new(InputKind.Hold, game.Settings.Bindings["forward"], ForwardMs));
                    _moveUntil = run.NowMs + ForwardMs + 1000;
                    Next(Phase.Right, run);
                }
                else if (_phase == Phase.Right && Has("homeInside"))
                {
                    run.Stage("seed.approach", $"right attempt={_approach.Reentries + 1}");
                    run.Send(new(InputKind.Hold, game.Settings.Bindings["right"], RightMs));
                    _moveUntil = run.NowMs + RightMs;
                    Next(Phase.Interact, run);
                }
                else if (_phase is Phase.Interact or Phase.Open && Has("homeInside") && run.NowMs >= _retryAt)
                {
                    if (!_approach.TryReenter()) return run.Unavailable("seed.unconfirmed", _phase.ToString());
                    _reenter = true;
                    run.Stage("seed.reenter", $"attempt={_approach.Reentries}");
                    game.Key(run, scene, "homestead", 600);
                    Next(Phase.Leave, run);
                }
                break;
            case Phase.Select:
                if (Has("reward") && Actions > 0 && Retry()) game.Click(run, scene, "reward", 800);
                if (!Has("shop")) break;
                if (Has("soldOut") && !Has("offer"))
                {
                    if (!_sold) { _sold = true; break; }
                    schedule.Index = schedule.Index with { SeedDay = GameDay.Today };
                    run.Stage("seed.soldOut");
                    Next(Phase.Close, run);
                    break;
                }
                _sold = false;
                if (Has("max") || Has("buy") || game.Click(run, scene, "offer", 500))
                {
                    _shopDay = GameDay.Today;
                    _selection = default;
                    _selection.Sent(run.NowMs);
                    Next(Phase.Maximum, run);
                }
                break;
            case Phase.Maximum:
                if (Has("shop") && (Has("buy") || game.Click(run, scene, "max", 500)))
                {
                    _selection.Sent(run.NowMs);
                    Next(Phase.Confirm, run);
                }
                break;
            case Phase.Confirm:
                if (Has("shop") && game.Click(run, scene, "buy", 550))
                {
                    _cart = Cart();
                    Next(Phase.Reward, run);
                }
                break;
            case Phase.Reward:
                if (!Has("reward"))
                {
                    if (Has("shop") && Has("buy") && GameDay.Today == _shopDay &&
                        _cart != null && Cart() == _cart && Retry())
                    {
                        game.Click(run, scene, "buy", 550);
                        run.Stage("seed.recheck", "buy attempt=2");
                    }
                    break;
                }
                game.Click(run, scene, "reward", 800);
                schedule.Index = schedule.Index with { SeedPurchaseDay = _shopDay };
                run.Stage("seed.reward", $"actions={++Actions}");
                run.Update(run.Live with { CompletedActions = Actions });
                Next(Phase.Select, run);
                break;
            case Phase.Close:
                if (Has("shop") || Has("insufficient"))
                {
                    if (_repeats == 0) _retryAt = 0;
                    if (Retry(3)) game.Key(run, scene, "menu", 950);
                }
                else if (Has("homeInside") || Has("shopInteract"))
                {
                    game.Key(run, scene, "homestead", 600);
                    Next(Phase.Leave, run);
                }
                break;
            case Phase.Leave:
                if (game.Click(run, scene, "homeLeave", 1200)) { Next(Phase.Return, run); break; }
                if (Has("homeInside") || Has("shopInteract"))
                {
                    if (Retry()) game.Key(run, scene, "homestead", 600);
                    break;
                }
                goto case Phase.Return;
            case Phase.Return:
                if (Has("homeLeave"))
                {
                    if (Retry()) game.Click(run, scene, "homeLeave", 1200);
                    break;
                }
                if (!Has("homeInside") && !Has("shopInteract") && await game.ReadWorldAsync(frame, cancel).ConfigureAwait(false) is { } worldScene)
                {
                    if (!_reenter) return _partial ? StepResult.Partial : StepResult.Done;
                    _reenter = false;
                    _approach.ResetArrival();
                    game.Key(run, worldScene, "homestead", 500);
                    Next(Phase.Enter, run);
                }
                break;
        }
        return StepResult.Continue;
    }
}
