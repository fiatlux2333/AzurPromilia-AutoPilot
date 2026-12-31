using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Apap.Core;

public sealed record NotifyMail(string From, string Host, int Port, bool StartTls)
{
    internal static bool Mailbox(string address) => address.Length is > 2 and <= 254 &&
        !address.Any(char.IsControl) && System.Net.Mail.MailAddress.TryCreate(address, out var parsed) &&
        parsed.Address == address && parsed.Host.Contains('.');
}

public sealed record NotifyTarget(string Id, string Kind, string Address, string Secret = "", NotifyMail? Mail = null)
{
    // Blank fields from the UI reference an existing target only. Replacements never inherit a key.
    public NotifyTarget Resolve(NotifyOptions saved)
    {
        if (Address != "" || Secret != "" || Mail != null) return Checked();
        return saved.Targets.FirstOrDefault(t => t.Id == Id && t.Kind == Kind) ?? throw new DataError("notify.settings");
    }

    // The address usually contains the only credential, so it never enters a log or an error.
    public NotifyTarget Checked()
    {
        var next = this with { Address = (Address ?? "").Trim(), Secret = (Secret ?? "").Trim() };
        if (string.IsNullOrEmpty(Id) || Id.Length > 64) throw new DataError("error.json");
        if (Kind == "email")
        {
            if (Mail == null) throw new DataError("notify.mailConfig");
            var mail = Mail with { From = (Mail.From ?? "").Trim(), Host = (Mail.Host ?? "").Trim() };
            string recipient = next.Address.Length == 0 ? mail.From : next.Address;
            if (!NotifyMail.Mailbox(mail.From) || !NotifyMail.Mailbox(recipient)) throw new DataError("notify.mailAddress");
            if (mail.Host.Length is 0 or > 253 || Uri.CheckHostName(mail.Host) == UriHostNameType.Unknown ||
                mail.Port is < 1 or > 65535 || next.Secret.Length is 0 or > 256 || next.Secret.Any(char.IsControl))
                throw new DataError("notify.mailConfig");
            return next with { Address = recipient, Mail = mail };
        }
        bool valid = Mail == null && next.Address.Length <= 2048 && next.Secret.Length <= 256 && Kind switch
        {
            "serverChan" => Notifications.ServerChanUrl(next.Address) != null,
            "discord" or "weCom" or "feishu" => Uri.TryCreate(next.Address, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps,
            "webhook" => Uri.TryCreate(next.Address, UriKind.Absolute, out var url) && url.Scheme is "https" or "http",
            _ => false
        };
        return valid ? next : throw new DataError(Kind == "serverChan" ? "notify.badKey" : "notify.badAddress");
    }
}

public sealed record NotifyOptions(NotifyTarget[] Targets, string[] Events)
{
    public NotifyOptions Checked() => Targets is { Length: <= 10 } && Events is { Length: <= 64 } &&
        Targets.All(t => t != null) && Targets.DistinctBy(t => t.Id).Count() == Targets.Length
            ? this with { Targets = [.. Targets.Select(t => t.Checked())], Events = [.. Events.Distinct()] }
            : throw new DataError("error.json");
}

/// <summary>Group picks the card colour, so pictures of one map look alike.</summary>
public sealed record NotifyPicture(string Title, byte[] Jpeg, string Caption = "", int Group = 0);

/// <summary>What a feature hands over. Every service gets the same content in the richest form it accepts.</summary>
public sealed record Notice(string Event, string Title, string Text, NotifyPicture[] Pictures)
{
    // For a service that already shows every caption beside its picture.
    public string? Brief { get; init; }
}

public static partial class Notifications
{
    // Services limit a message differently. Discord counts characters and WeCom counts UTF-8 bytes.
    private const int DiscordText = 1900, DiscordPictures = 10, WeComBytes = 2000, WeComPictures = 15, WeComPictureBytes = 2 * 1024 * 1024;

    private static readonly int[] Colours = [0x3BA55D, 0x5865F2, 0xE67E22, 0x9B59B6];

    [GeneratedRegex(@"^sctp(\d+)t\w+$", RegexOptions.IgnoreCase)] private static partial Regex ServerChan3();
    [GeneratedRegex(@"^SCT\w+$", RegexOptions.IgnoreCase)] private static partial Regex ServerChanTurbo();

    internal static string? ServerChanUrl(string key) =>
        ServerChan3().Match(key) is { Success: true } match ? $"https://{match.Groups[1].Value}.push.ft07.com/send/{key}.send" :
        ServerChanTurbo().IsMatch(key) ? $"https://sctapi.ftqq.com/{key}.send" : null;

    public static string FeishuSign(long seconds, string secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes($"{seconds}\n{secret}"), Array.Empty<byte>()));

    // Break at lines. A single line longer than the limit is cut.
    public static List<string> Split(string text, int limit, Func<string, int> size)
    {
        var parts = new List<string>();
        string part = "";
        foreach (string row in text.Split('\n'))
        {
            string line = row;
            while (line.Length > 0 && size(line) > limit) line = line[..^1];
            string next = part.Length == 0 ? line : part + "\n" + line;
            if (size(next) <= limit) { part = next; continue; }
            parts.Add(part);
            part = line;
        }
        if (part.Length > 0) parts.Add(part);
        return parts;
    }

    private static HttpRequestMessage Post(string url, object body) => new(HttpMethod.Post, url)
        { Content = new StringContent(JsonSerializer.Serialize(body, JsonFile.Options), Encoding.UTF8, "application/json") };

    /// <summary>Requests in sending order. Each call of an item creates a fresh request, so it can be retried.</summary>
    public static List<Func<HttpRequestMessage>> Requests(NotifyTarget target, Notice notice, DateTimeOffset now)
    {
        string full = notice.Text.Length == 0 ? notice.Title : notice.Title + "\n" + notice.Text;
        var requests = new List<Func<HttpRequestMessage>>();
        switch (target.Kind)
        {
            case "discord":
                var texts = Split($"**{notice.Title}**\n{notice.Brief ?? notice.Text}".TrimEnd(), DiscordText, s => s.Length);
                var groups = notice.Pictures.Chunk(DiscordPictures).ToArray();
                // The pictures follow the last part of the text.
                for (int i = 0; i < texts.Count - 1 + Math.Max(1, groups.Length); i++)
                {
                    string content = i < texts.Count ? texts[i] : "";
                    var pictures = i >= texts.Count - 1 && groups.Length > 0 ? groups[i - texts.Count + 1] : [];
                    requests.Add(() => Discord(target.Address, content, pictures));
                }
                break;
            case "weCom":
                foreach (string content in Split(full, WeComBytes, Encoding.UTF8.GetByteCount))
                    requests.Add(() => Post(target.Address, new { msgtype = "text", text = new { content } }));
                // One robot may send 20 messages a minute.
                foreach (var picture in notice.Pictures.Where(p => p.Jpeg.Length <= WeComPictureBytes).Take(WeComPictures))
                    requests.Add(() => Post(target.Address, new { msgtype = "image", image = new
                    {
                        base64 = Convert.ToBase64String(picture.Jpeg),
                        md5 = Convert.ToHexStringLower(MD5.HashData(picture.Jpeg))
                    } }));
                break;
            case "feishu":
                long seconds = now.ToUnixTimeSeconds();
                requests.Add(() => Post(target.Address, new
                {
                    timestamp = target.Secret.Length > 0 ? seconds.ToString() : null,
                    sign = target.Secret.Length > 0 ? FeishuSign(seconds, target.Secret) : null,
                    msg_type = "text", content = new { text = full }
                }));
                break;
            case "serverChan":
                requests.Add(() => Post(ServerChanUrl(target.Address)!, new
                {
                    title = notice.Title.Length > 32 ? notice.Title[..32] : notice.Title,
                    // Markdown joins single line breaks.
                    desp = notice.Text.Replace("\n", "\n\n")
                }));
                break;
            case "webhook":
                requests.Add(() => Post(target.Address, new
                {
                    @event = notice.Event, notice.Title, notice.Text, time = now,
                    pictures = notice.Pictures.Select(p => new { p.Title, p.Caption, type = "image/jpeg", base64 = Convert.ToBase64String(p.Jpeg) })
                }));
                break;
            default: throw new DataError("notify.badAddress");
        }
        return requests;
    }

    private static HttpRequestMessage Discord(string url, string content, NotifyPicture[] pictures)
    {
        var body = new
        {
            content, allowed_mentions = new { parse = Array.Empty<string>() },
            embeds = pictures.Select((p, i) => new { title = p.Title, color = Colours[p.Group % Colours.Length],
                footer = p.Caption.Length > 0 ? new { text = p.Caption } : null, image = new { url = $"attachment://{i}.jpg" } })
        };
        if (pictures.Length == 0) return Post(url, body);
        var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(body, JsonFile.Options), Encoding.UTF8, "application/json"), "payload_json" }
        };
        for (int i = 0; i < pictures.Length; i++)
        {
            var file = new ByteArrayContent(pictures[i].Jpeg);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, $"files[{i}]", $"{i}.jpg");
        }
        return new(HttpMethod.Post, url) { Content = form };
    }

    // These services answer 200 for a refused message and put the reason in the body.
    public static string? Refusal(string kind, string body)
    {
        string? field = kind switch { "weCom" => "errcode", "feishu" or "serverChan" => "code", _ => null };
        if (field == null) return null;
        try
        {
            using var reply = JsonDocument.Parse(body);
            return reply.RootElement.TryGetProperty(field, out var code) && code.TryGetInt64(out long value) && value == 0
                ? null : $"{field}={(code.ValueKind == JsonValueKind.Number ? code.GetRawText() : "?")}";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return field + "=?"; }
    }

    public static async Task SendAsync(NotifyTarget target, Notice notice, CancellationToken cancel)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "APAP-NEXT" } } };
        foreach (var create in Requests(target, notice, DateTimeOffset.UtcNow))
        {
            for (int attempt = 0; ; attempt++)
            {
                string problem;
                TimeSpan wait = TimeSpan.FromSeconds(2 << attempt);
                try
                {
                    using var request = create();
                    using var response = await client.SendAsync(request, cancel).ConfigureAwait(false);
                    int status = (int)response.StatusCode;
                    if (response.IsSuccessStatusCode)
                    {
                        string body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
                        if (Refusal(target.Kind, body) is not { } refusal) break;
                        throw new DataError("notify.refused", new InvalidDataException(refusal));
                    }
                    problem = "status=" + status;
                    if (status is not (429 or >= 500)) throw new DataError("notify.refused", new InvalidDataException(problem));
                    if (response.Headers.RetryAfter?.Delta is { } asked && asked > wait && asked < TimeSpan.FromSeconds(20)) wait = asked;
                }
                catch (HttpRequestException error) { problem = error.HttpRequestError.ToString(); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { problem = "timeout"; }
                if (attempt == 2) throw new DataError("notify.unreachable", new InvalidDataException(problem));
                await Task.Delay(wait, cancel).ConfigureAwait(false);
            }
        }
    }
}
