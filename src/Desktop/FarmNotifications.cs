using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Apap.Desktop;

// Never await the network on a discovery, the journal writer or an input path.
internal sealed class FarmNotifications
{
    internal const string PrivateFile = "farm-notifications.dpapi";
    private const string DefaultRelay = "https://notify.88480721.xyz:8443/api/notify/v1/";
    internal sealed record Edit(string Op, bool? Enabled = null, string? Url = null, string? Secret = null,
        string? Challenge = null);
    private sealed record Settings(bool Enabled = false, bool Webhook = false, string? Url = null,
        string? Secret = null, string? Token = null, string? Code = null, long Expires = 0,
        string? User = null, string? Nick = null, string? Group = null, bool? Receiving = null,
        string Relay = DefaultRelay);
    private sealed record Reply(string State, string? Token, string? Code, long Expires, string? User,
        string? Nick, string? Group, bool Enabled, string? Challenge);
    private sealed record Notice(Settings Destination, DateTimeOffset Time, Guid Id, string Map, string Action, string Evidence);
    private readonly string _file;
    private readonly RecentLog _log;
    private readonly SemaphoreSlim _change = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Notice> _queue = Channel.CreateBounded<Notice>(new BoundedChannelOptions(24)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _worker;
    private volatile Settings _current = new();
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 8192 };

    internal FarmNotifications(string root, RecentLog log)
    {
        _file = Path.Combine(root, PrivateFile);
        _log = log;
        if (File.Exists(_file))
        {
            try
            {
                byte[] plain = ProtectedData.Unprotect(JsonFile.Read<byte[]>(_file), null, DataProtectionScope.CurrentUser);
                _current = JsonSerializer.Deserialize<Settings>(plain, JsonFile.Options) ?? new();
                // Both official endpoints use the same relay database. Leave self-hosted credentials on their own host.
                if (_current.Relay == "https://ap.88480721.xyz/api/notify/v1/")
                    _current = _current with { Relay = DefaultRelay };
                // A former empty Webhook draft must not activate a previously bound QQ account.
                if (_current.Webhook && _current.Url == null) _current = _current with { Enabled = false, Webhook = false };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or DataError or CryptographicException)
            { _log.Add("notify.storage"); }
        }
        _worker = Task.Run(DeliverAsync);
    }

    internal void Post(string map, string action, string evidence)
    {
        var settings = _current;
        if (!settings.Enabled || action is not ("skip" or "pause") ||
            (settings.Webhook ? settings.Url == null : settings.User == null)) return;
        _queue.Writer.TryWrite(new(settings, DateTimeOffset.UtcNow, Guid.NewGuid(), map, action, evidence));
    }

    internal async Task StopAsync(TimeSpan grace)
    {
        _queue.Writer.TryComplete();
        _stop.CancelAfter(grace);
        await _worker.ConfigureAwait(false);
    }

    private static bool SameDestination(Settings a, Settings b) =>
        b.Enabled && a.Webhook == b.Webhook && (b.Webhook
            ? a.Url == b.Url && a.Secret == b.Secret : a.Relay == b.Relay && a.Token == b.Token && b.User != null);

    private async Task DeliverAsync()
    {
        var cancel = _stop.Token;
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(cancel).ConfigureAwait(false))
            {
                var settings = item.Destination;
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    version = 1, @event = "farm.special_found", eventId = item.Id, time = item.Time,
                    data = new { map = item.Map, action = item.Action, evidence = item.Evidence }
                }, JsonFile.Options);
                foreach (int delay in new[] { 0, 3, 10, 25, 50, 90 })
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), cancel).ConfigureAwait(false);
                    if (!SameDestination(settings, _current) || DateTimeOffset.UtcNow - item.Time >= TimeSpan.FromMinutes(5)) break;
                    try
                    {
                        using var msg = Message(settings.Webhook ? settings.Url! : settings.Relay + "event", payload,
                            settings.Webhook ? null : settings.Token);
                        if (settings.Webhook && settings.Secret is { Length: > 0 } secret)
                        {
                            string signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload));
                            msg.Headers.Add("X-APAP-Signature", "sha256=" + signature);
                        }
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(TimeSpan.FromSeconds(9));
                        using var response = await Http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                        if (Challenge(response))
                        {
                            _log.Add("notify.challenge", ChallengeDetail(response, settings.Webhook ? "webhook" : "event"));
                            break;
                        }
                        if (response.IsSuccessStatusCode)
                        {
                            if (!settings.Webhook)
                            {
                                var body = await ReadReply(response, timeout.Token).ConfigureAwait(false);
                                if (body.State == "muted") { _log.Add("notify.muted"); break; }
                                if (body.State is not ("queued" or "duplicate")) throw new DataError("notify.network");
                            }
                            _log.Add("notify.accepted");
                            break;
                        }
                        if ((int)response.StatusCode < 500 &&
                            response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests))
                        {
                            _log.Add(response.StatusCode == HttpStatusCode.Unauthorized && !settings.Webhook
                                ? "notify.revoked" : "notify.failed");
                            break;
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or
                        JsonException or InvalidOperationException or FormatException or DataError)
                    { cancel.ThrowIfCancellationRequested(); }
                    if (delay == 90) _log.Add("notify.failed");
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    private static HttpRequestMessage Message(string url, byte[] payload, string? token)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(payload) };
        msg.Headers.UserAgent.ParseAdd("APAP-NEXT/1.0 (farm-notifications)");
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (token != null) msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return msg;
    }

    private static async Task<Reply> ReadReply(HttpResponseMessage response, CancellationToken cancel)
    {
        await response.Content.LoadIntoBufferAsync(8192, cancel).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Reply>(await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false),
            JsonFile.Options) ?? throw new DataError("notify.network");
    }

    private static bool Challenge(HttpResponseMessage response) =>
        response.Headers.TryGetValues("cf-mitigated", out var values) && values.Contains("challenge", StringComparer.OrdinalIgnoreCase);

    // Only include the operation and the edge request ID. Never log URLs, response bodies or authorization.
    private static string ChallengeDetail(HttpResponseMessage response, string operation)
    {
        string detail = $"op={operation} http={(int)response.StatusCode}";
        if (!response.Headers.TryGetValues("cf-ray", out var values)) return detail;
        string? id = values.FirstOrDefault()?.Split('-', 2)[0];
        return id is { Length: 16 } && id.All(char.IsAsciiHexDigit) ? $"{detail} RayID={id}" : detail;
    }

    private static async Task<Reply> Call(string relay, string op, string? token, string? challenge, CancellationToken cancel)
    {
        using var msg = Message(relay + op, JsonSerializer.SerializeToUtf8Bytes(new { challenge }, JsonFile.Options), token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        using var response = await Http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (Challenge(response))
        {
            var error = new DataError("notify.challenge");
            error.Data["notify.detail"] = ChallengeDetail(response, op);
            throw error;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized && token != null)
            return new("missing", null, null, 0, null, null, null, false, null);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new DataError("notify.limit");
        if (!response.IsSuccessStatusCode) throw new DataError("notify.network");
        return await ReadReply(response, timeout.Token).ConfigureAwait(false);
    }

    internal async Task<object> CommandAsync(Edit edit, CancellationToken cancel)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
        await _change.WaitAsync(cts.Token).ConfigureAwait(false);
        try
        {
            var next = _current;
            switch (edit.Op)
            {
                case "read": break;
                case "toggle": next = next with { Enabled = edit.Enabled == true }; break;
                case "relay": next = next with { Webhook = false }; break;
                case "webhook" when next.Url != null: next = next with { Webhook = true }; break;
                case "save" when next.Webhook && next.Url != null:
                    if (edit.Url is not { Length: > 0 and <= 2048 } url ||
                        !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                        uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || edit.Secret?.Length > 256)
                        throw new DataError("notify.hookAddress");
                    next = next with { Url = uri.AbsoluteUri, Secret = edit.Secret, Webhook = true };
                    break;
                case "clear" when next.Webhook:
                    next = next with { Enabled = false, Webhook = false, Url = null, Secret = null };
                    break;
                case "endpoint" when next.Token == null:
                    if (string.IsNullOrWhiteSpace(edit.Url)) next = next with { Relay = DefaultRelay };
                    else if (edit.Url.Length <= 512 && Uri.TryCreate(edit.Url, UriKind.Absolute, out var endpoint) &&
                        endpoint.Scheme == Uri.UriSchemeHttps && endpoint.UserInfo.Length == 0 &&
                        endpoint.Fragment.Length == 0 && endpoint.Query.Length == 0 && endpoint.AbsolutePath == "/")
                        next = next with { Relay = endpoint.AbsoluteUri + "api/notify/v1/" };
                    else throw new DataError("notify.endpointInvalid");
                    break;
                case "start" when next.Token == null:
                {
                    var reply = await Call(next.Relay, "start", null, null, cts.Token).ConfigureAwait(false);
                    if (reply.Token?.Length != 43 || reply.Code?.Length != 8) throw new DataError("notify.network");
                    next = next with { Token = reply.Token, Code = reply.Code, Expires = reply.Expires };
                    break;
                }
                case "status" or "confirm" or "unbind" when next.Token != null:
                {
                    var reply = await Call(next.Relay, edit.Op, next.Token, edit.Challenge, cts.Token).ConfigureAwait(false);
                    if (reply.State is "missing" or "removed")
                        next = next with { Token = null, User = null, Nick = null, Group = null, Code = null, Expires = 0, Receiving = null };
                    else if (reply.State == "bound" && reply.User != null)
                        next = next with { User = reply.User, Group = reply.Group, Nick = reply.Nick, Code = null,
                            Expires = 0, Receiving = reply.Enabled };
                    else if (reply.State == "claimed")
                    {
                        next = next with { Code = null, Nick = reply.Nick, Group = reply.Group };
                        return View(next, reply.Challenge, reply.User);
                    }
                    else if (reply.State != "waiting") throw new DataError("notify.network");
                    break;
                }
                default: throw new DataError("error.json");
            }
            if (next != _current)
            {
                byte[] data = JsonSerializer.SerializeToUtf8Bytes(next, JsonFile.Options);
                JsonFile.Save(_file, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
                _current = next;
            }
            return View(next, null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException && !cancel.IsCancellationRequested)
        { throw new DataError("notify.network"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new DataError("notify.storage"); }
        finally { _change.Release(); }
    }

    private static object View(Settings s, string? challenge, string? claimedUser = null) => new
    {
        s.Enabled, s.Webhook, host = s.Url == null ? null : new Uri(s.Url).Host, signed = !string.IsNullOrEmpty(s.Secret),
        endpoint = s.Relay == DefaultRelay ? null : new Uri(s.Relay).Authority,
        s.Code, s.Expires, s.Nick, s.Group, s.Receiving, user = claimedUser ?? s.User, challenge,
        state = challenge != null ? "claimed" : s.User != null ? "bound" : s.Token != null ? "waiting" : "none"
    };
}
