using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Apap.Windows;

// One JSON line in, one JSON line out. A run holds its connection until the workflow ends.
public static class ExternalPipe
{
    private const string Name = "ApapNext.External";
    private const int MaxLine = 64 * 1024;

    // The workbench may be elevated while its caller is not, so grant the account instead of the token owner.
    private static NamedPipeServerStream Open()
    {
        using var user = WindowsIdentity.GetCurrent();
        var access = new PipeSecurity();
        access.SetAccessRuleProtection(true, false);
        access.AddAccessRule(new(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, access);
    }

    public static async Task ListenAsync(Func<string, CancellationToken, Task<string>> reply, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = Open();
                await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
                _ = ServeAsync(pipe, reply, cancel);
            }
            catch (Exception error)
            {
                pipe?.Dispose();
                if (cancel.IsCancellationRequested) return;
                Trace.TraceError("External pipe: {0}", error);
                try { await Task.Delay(1000, cancel).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe, Func<string, CancellationToken, Task<string>> reply, CancellationToken cancel)
    {
        await using (pipe)
        {
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                idle.CancelAfter(TimeSpan.FromSeconds(10));
                string line = await ReadAsync(pipe, MaxLine, idle.Token).ConfigureAwait(false);
                await WriteAsync(pipe, await reply(line, cancel).ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false);
                pipe.WaitForPipeDrain();
            }
            // A caller that left early does not end its workflow; --stop does.
            catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException) { }
        }
    }

    /// <summary>Null when no workbench is listening yet.</summary>
    public static async Task<string?> AskAsync(string line, CancellationToken cancel)
    {
        await using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(1000, cancel).ConfigureAwait(false); }
        catch (Exception error) when (error is TimeoutException or IOException) { return null; }
        await WriteAsync(pipe, line, cancel).ConfigureAwait(false);
        return await ReadAsync(pipe, int.MaxValue, cancel).ConfigureAwait(false);
    }

    private static async Task WriteAsync(PipeStream pipe, string line, CancellationToken cancel) =>
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), cancel).ConfigureAwait(false);

    private static async Task<string> ReadAsync(PipeStream pipe, int limit, CancellationToken cancel)
    {
        using var text = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (true)
        {
            int count = await pipe.ReadAsync(buffer, cancel).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException();
            int end = Array.IndexOf(buffer, (byte)'\n', 0, count);
            text.Write(buffer, 0, end < 0 ? count : end);
            if (text.Length > limit) throw new InvalidDataException();
            if (end >= 0) return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
        }
    }
}
