using Apap.Core;
using Apap.Games.AzurPromilia;
using System.Text;
using System.Text.Json;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void NotificationChecks()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1599360473);
        static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        static JsonElement Json(HttpRequestMessage request) => JsonDocument.Parse(Body(request)).RootElement;
        NotifyPicture[] Pictures(int count) => [.. Enumerable.Range(1, count).Select(i => new NotifyPicture($"p{i}", [1, 2, (byte)i]))];
        var brief = new Notice("e", "Title", "one\ntwo", []);

        var parts = Notifications.Split("aa\nbb\ncccccc", 5, s => s.Length);
        Check(parts.SequenceEqual(["aa\nbb", "ccccc"]), "long messages break at lines and only cut an oversized line");
        string chinese = string.Join('\n', Enumerable.Repeat("奇波奇波奇波", 200));
        Check(Notifications.Split(chinese, 2000, Encoding.UTF8.GetByteCount) is { Count: > 1 } split &&
            split.All(p => Encoding.UTF8.GetByteCount(p) <= 2000) && string.Join('\n', split) == chinese, "byte limits lose no line");

        var discord = new NotifyTarget("1", "discord", "https://discord.com/api/webhooks/1/x");
        Check(Json(Notifications.Requests(discord, brief, now).Single()()).GetProperty("content").GetString() == "**Title**\none\ntwo", "discord text");
        var saved = new NotifyOptions([discord with { Secret = "first" }], ["special.find"]);
        var masked = discord with { Address = "" };
        Check(masked.Resolve(saved) == saved.Targets[0], "a saved destination can be used without returning credentials");
        Check((masked with { Address = "https://example.org/new" }).Resolve(saved).Secret == "",
            "editing a webhook never forwards the previous signing key");
        foreach (var invalid in new[] { masked with { Id = "missing" }, masked with { Kind = "webhook" } })
        {
            bool refused = false;
            try { invalid.Resolve(saved); }
            catch (DataError) { refused = true; }
            Check(refused, "a destination reference requires both matching id and kind");
        }
        var many = Notifications.Requests(discord, brief with { Pictures = Pictures(12) }, now);
        string first = Body(many[0]()), second = Body(many[1]());
        Check(many.Count == 2 && first.Contains("files[9]") && !first.Contains("files[10]") && second.Contains("files[1]") &&
            first.Contains("attachment://9.jpg") && second.Contains("\"content\":\"\""), "discord takes ten pictures a message");
        var both = Notifications.Requests(discord, brief with { Text = string.Join('\n', Enumerable.Repeat(new string('a', 99), 40)), Pictures = Pictures(1) }, now);
        Check(both.Count == 3 && !Body(both[0]()).Contains("files[0]") && Body(both[2]()).Contains("files[0]"), "pictures follow the last part of a long text");

        var card = Json(Notifications.Requests(discord, brief with { Brief = "short" }, now)[0]());
        string withCard = Body(Notifications.Requests(discord, brief with { Pictures = [new("p", [1], "near", 5)] }, now)[0]());
        Check(card.GetProperty("content").GetString() == "**Title**\nshort" && withCard.Contains("\"footer\":{\"text\":\"near\"}"),
            "discord shows captions on the cards and keeps the text short");

        var weCom = Notifications.Requests(new("1", "weCom", "https://qyapi.weixin.qq.com/x"), brief with { Pictures = Pictures(30) }, now);
        var image = Json(weCom[1]()).GetProperty("image");
        Check(weCom.Count == 16 && image.GetProperty("base64").GetString() == "AQIB" &&
            image.GetProperty("md5").GetString() == Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData([1, 2, 1])),
            "wecom pictures carry the digest of the raw file and stay below the rate limit");

        // The digest is keyed with "timestamp\nsecret" over an empty message.
        Check(Notifications.FeishuSign(1599360473, "demo") == Convert.ToBase64String(new System.Security.Cryptography.HMACSHA256(
            Encoding.UTF8.GetBytes("1599360473\ndemo")).ComputeHash([])), "feishu signature");
        Check(!Json(Notifications.Requests(new("1", "feishu", "https://a/b"), brief, now)[0]()).TryGetProperty("sign", out _) &&
            Json(Notifications.Requests(new("1", "feishu", "https://a/b", "s"), brief, now)[0]()).GetProperty("timestamp").GetString() == "1599360473",
            "feishu signs only with a secret");

        Check(Notifications.Requests(new("1", "serverChan", "sctp123tabc"), brief, now)[0]().RequestUri!.Host == "123.push.ft07.com" &&
            Notifications.Requests(new("1", "serverChan", "SCT9Tabc"), brief, now)[0]().RequestUri!.AbsolutePath == "/SCT9Tabc.send", "both serverchan key formats");
        var hook = Json(Notifications.Requests(new("1", "webhook", "http://localhost/x"), brief with { Pictures = Pictures(1) }, now)[0]());
        Check(hook.GetProperty("event").GetString() == "e" && hook.GetProperty("pictures")[0].GetProperty("base64").GetString() == "AQIB", "custom webhook");

        Check(Notifications.Refusal("weCom", """{"errcode":0}""") == null && Notifications.Refusal("weCom", """{"errcode":93000}""") == "errcode=93000" &&
            Notifications.Refusal("feishu", """{"code":19021}""") == "code=19021" && Notifications.Refusal("serverChan", "<html>") != null &&
            Notifications.Refusal("discord", "") == null, "a refusal inside a successful response is a failure");

        static bool Bad(NotifyTarget target)
        {
            try { target.Checked(); return false; }
            catch (DataError) { return true; }
        }
        Check(Bad(new("1", "discord", "http://discord.com/x")) && Bad(new("1", "serverChan", "https://a/b")) && Bad(new("1", "mail", "https://a")) &&
            Bad(new("1", "webhook", "file:///c:/x")) && !Bad(new("1", "webhook", " http://127.0.0.1:8080/x ")), "reject unusable addresses");

        var sender = new NotifyMail("user@example.org", "smtp.example.org", 465, false);
        var email = new NotifyTarget("mail", "email", "", "app-code", sender);
        var self = email.Checked();
        Check(self.Address == sender.From && self.Mail == sender && self.Secret == "app-code",
            "an empty recipient sends to the authenticated address");
        var other = (email with { Address = "  receiver@example.org  ", Mail = sender with { Port = 587, StartTls = true } }).Checked();
        Check(other.Address == "receiver@example.org" && other.Mail is { Port: 587, StartTls: true },
            "an explicit mailbox and mandatory TLS upgrade are preserved");
        var stored = new NotifyOptions([other], ["special.find"]);
        Check(new NotifyTarget("mail", "email", "").Resolve(stored) == other,
            "testing or toggling saved mail never requires a credential round trip");
        Check(Bad(email with { Mail = null }) && Bad(email with { Secret = " " }) &&
            Bad(email with { Mail = sender with { Host = "smtp://example.org" } }) &&
            Bad(email with { Mail = sender with { Port = 0 } }) && Bad(email with { Mail = sender with { Port = 65536 } }),
            "mail requires a host, port and app password");
        Check(Bad(email with { Address = "a@example.org, b@example.org" }) &&
            Bad(email with { Address = "a@example.org\r\nBcc:b@example.org" }) &&
            Bad(email with { Mail = sender with { From = "no-mailbox" } }),
            "mail only accepts a single sender and recipient");
        bool missingSecret = false;
        try { (email with { Secret = "", Mail = sender with { Host = "new.example.org" } }).Resolve(stored); }
        catch (DataError) { missingSecret = true; }
        Check(missingSecret && Bad(discord with { Mail = sender }), "saved authorization cannot move to another server");

        (string, WorldPoint)[] nodes = [("a", new(100, 100)), ("b", new(500, 500))];
        Check(NearTeleport.Find(nodes, new(100, 40), 2) is { Label: "a", Compass: 0, Meters: 30 } &&
            NearTeleport.Find(nodes, new(130, 130), 1) is { Compass: 3 } && NearTeleport.Find(nodes, new(400, 500), 1) is { Label: "b", Compass: 6 } &&
            NearTeleport.Find([], new(1, 1), 1) == null, "directions from the nearest teleport, with map Y growing south");
    }
}
