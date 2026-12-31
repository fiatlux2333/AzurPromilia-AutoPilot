using System.Collections.Concurrent;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _asked = new();
    private TaskCompletionSource _pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The page announces itself after loading its saved workflows, and again after every reload.
    private bool ReceiveExternal(JsonElement message)
    {
        if (message.TryGetProperty("externalReady", out var ready))
        {
            if (ready.GetBoolean()) _pageReady.TrySetResult();
            else
            {
                if (_pageReady.Task.IsCompleted) _pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                foreach (var waiter in _asked.Values) waiter.TrySetException(new DataError("cli.page"));
            }
            return true;
        }
        if (!message.TryGetProperty("external", out var id)) return false;
        if (_asked.TryRemove(id.GetString() ?? "", out var asked))
        {
            if (message.TryGetProperty("error", out var error)) asked.TrySetException(new DataError(error.GetString()!));
            else asked.TrySetResult(message.Clone());
        }
        return true;
    }

    internal async Task<JsonElement> AskPage(object value, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closing.Token);
        await _pageReady.Task.WaitAsync(TimeSpan.FromSeconds(90), linked.Token);
        string id = Guid.NewGuid().ToString();
        var waiter = _asked[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _web!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { @event = "external", id, value }, JsonFile.Options));
            // Connecting a cloud game can hold the start as long as the page's own button would wait.
            return await waiter.Task.WaitAsync(TimeSpan.FromMinutes(11), linked.Token);
        }
        finally { _asked.TryRemove(id, out _); }
    }

    // Read commands only. They do not pass through the page, which receives no ticks while minimized.
    internal async Task<T> AskBackend<T>(string command, object body, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closing.Token);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        var value = JsonSerializer.SerializeToElement(body, JsonFile.Options);
        if (_remote == null)
        {
            var data = await Task.Run(() => _workspace!.InvokeAsync(command, value, null, 0, token), token);
            return JsonSerializer.SerializeToElement(data, JsonFile.Options).Deserialize<T>(JsonFile.Options)!;
        }
        string reply = await _remote.Ask("invoke", new { id = Guid.NewGuid().ToString(), command, body = value, file = (string?)null }).WaitAsync(token);
        using var doc = JsonDocument.Parse(reply);
        if (!doc.RootElement.GetProperty("ok").GetBoolean()) throw new DataError(doc.RootElement.GetProperty("error").GetString()!);
        return doc.RootElement.GetProperty("data").Deserialize<T>(JsonFile.Options)!;
    }
}
