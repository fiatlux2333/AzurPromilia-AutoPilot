using System.Security.Cryptography;

namespace Apap.Desktop;

internal static class NotificationStore
{
    private const string Current = "notifications.dpapi", Legacy = "notifications.json";

    internal static bool Private(string name) =>
        name.StartsWith(Current, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(Legacy, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(FarmNotifications.PrivateFile, StringComparison.OrdinalIgnoreCase);

    internal static NotifyOptions Read(string root)
    {
        try
        {
            string file = Path.Combine(root, Current);
            if (File.Exists(file))
            {
                var bytes = ProtectedData.Unprotect(JsonFile.Read<byte[]>(file), null, DataProtectionScope.CurrentUser);
                return (JsonSerializer.Deserialize<NotifyOptions>(bytes, JsonFile.Options) ??
                    throw new DataError("error.json")).Checked();
            }
            string old = Path.Combine(root, Legacy);
            if (!File.Exists(old)) return new([], ["patrol.report"]);
            var options = JsonFile.Read<NotifyOptions>(old).Checked();
            Save(root, options);
            File.Delete(old);
            return options;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or DataError)
        { throw new DataError("notify.storage"); }
    }

    internal static void Save(string root, NotifyOptions options)
    {
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(options, JsonFile.Options);
            JsonFile.Save(Path.Combine(root, Current), ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new DataError("notify.storage"); }
    }

    internal static object View(NotifyOptions options) => new
    {
        options.Events,
        targets = options.Targets.Select(t => new
        {
            t.Id, t.Kind, address = "", secret = "",
            hint = t.Kind switch
            {
                "serverChan" => "",
                "email" => t.Address[..1] + "***" + t.Address[t.Address.LastIndexOf('@')..],
                _ => new Uri(t.Address).Host
            }
        }).ToArray()
    };
}
