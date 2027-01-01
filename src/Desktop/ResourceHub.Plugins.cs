using Microsoft.Web.WebView2.Core;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    // The workshop page can only open the local catalog. Only the local UI can request a
    // read. Use the HTTPS response from WebView2, never a catalog or ZIP sent by page JS.
    private async Task<JsonElement> CommunityResponse(JsonElement body, CancellationToken cancel)
    {
        if (body.TryGetProperty("hubResponse", out _)) throw new DataError("error.command");
        string? action = body.GetProperty("action").GetString();
        if (action is not ("refresh" or "download") || !_hubReady ||
            _hub?.CoreWebView2 is not { Source: HubAddress } core) return body;
        string? digest = action == "download" ? body.GetProperty("digest").GetString() : null;
        if (action == "download" && !PackFiles.IsHash(digest)) throw new DataError("community.digest");
        string path = action == "refresh" ? Workbench.CommunityCatalogPath : "download/" + digest;
        string url = Workbench.CommunityAddress + path;
        int limit = action == "refresh" ? 4 * 1024 * 1024 : CommunityArchive.Limit;
        var receive = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        async void Response(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
        {
            try
            {
                if (args.Request.Uri != url || args.Request.Method != "GET") return;
                if (args.Response.StatusCode != 200) throw new DataError("community.offline");
                using var input = await args.Response.GetContentAsync() ?? throw new DataError("community.offline");
                using var output = new MemoryStream();
                byte[] buffer = new byte[16384];
                int n;
                while ((n = await input.ReadAsync(buffer, token)) > 0)
                {
                    if (output.Length + n > limit) throw new DataError("community.schema");
                    output.Write(buffer, 0, n);
                }
                receive.TrySetResult(output.ToArray());
            }
            catch (Exception e) { receive.TrySetException(e); }
        }
        core.WebResourceResponseReceived += Response;
        try
        {
            // Same-origin public GET on the user's open workshop, with normal browser verification.
            string request = "void fetch(" + JsonSerializer.Serialize(url) +
                ", {cache:'no-store',redirect:'error'}).then(r=>r.arrayBuffer()).catch(()=>{})";
            await core.ExecuteScriptAsync(request).WaitAsync(token);
            var bytes = await receive.Task.WaitAsync(token);
            if (!_hubReady || _hub?.CoreWebView2 != core || core.Source != HubAddress)
                throw new DataError("community.offline");
            return JsonSerializer.SerializeToElement(new { action, digest, hubResponse = bytes });
        }
        catch (Exception error) when (!cancel.IsCancellationRequested && error is not DataError)
        { throw new DataError("community.offline", error); }
        finally
        {
            if (_hub?.CoreWebView2 == core) core.WebResourceResponseReceived -= Response;
        }
    }
}
