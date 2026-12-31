using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Apap.Desktop;

internal static class EmailNotifications
{
    internal static MimeMessage Compose(NotifyTarget target, Notice notice)
    {
        var message = new MimeMessage
        {
            Subject = "[APAP NEXT] " + notice.Title.ReplaceLineEndings(" ")
        };
        message.From.Add(new MailboxAddress("APAP NEXT", target.Mail!.From));
        message.To.Add(new MailboxAddress("", target.Address));
        var body = new BodyBuilder { TextBody = string.IsNullOrEmpty(notice.Text) ? notice.Title : notice.Text };
        // Leave room for MIME encoding. The text still lists every find in a long report.
        int remaining = 6 * 1024 * 1024;
        foreach (var picture in notice.Pictures)
        {
            if (body.Attachments.Count >= 15) break;
            if (picture.Jpeg.Length == 0 || picture.Jpeg.Length > remaining) continue;
            remaining -= picture.Jpeg.Length;
            body.Attachments.Add($"APAP-{body.Attachments.Count + 1:D2}.jpg", picture.Jpeg, new ContentType("image", "jpeg"));
        }
        message.Body = body.ToMessageBody();
        return message;
    }

    internal static async Task SendAsync(NotifyTarget target, Notice notice, CancellationToken cancel)
    {
        var settings = target.Mail!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        try
        {
            using var message = Compose(target, notice);
            for (int attempt = 0; ; attempt++)
            {
                using var client = new SmtpClient();
                bool submitting = false;
                try
                {
                    await client.ConnectAsync(settings.Host, settings.Port, settings.StartTls ?
                        SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, token).ConfigureAwait(false);
                    await client.AuthenticateAsync(settings.From, target.Secret, token).ConfigureAwait(false);
                    submitting = true;
                    await client.SendAsync(message, token).ConfigureAwait(false);
                    // Once accepted, a failed QUIT must never trigger a second delivery.
                    try { await client.DisconnectAsync(true, token).ConfigureAwait(false); }
                    catch (Exception e) when (e is IOException or SocketException or ProtocolException or OperationCanceledException) { }
                    return;
                }
                catch (SmtpCommandException e) when (attempt < 2 && (int)e.StatusCode is >= 400 and < 500) { }
                catch (Exception e) when (!submitting && attempt < 2 && e is IOException or SocketException) { }
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        // SMTP replies can include addresses or authentication details. Never surface the raw exception.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new DataError(error switch
            {
                AuthenticationException or ServiceNotAuthenticatedException => "notify.mailAuth",
                SslHandshakeException or System.Security.Authentication.AuthenticationException or NotSupportedException => "notify.mailTls",
                SmtpCommandException => "notify.mailRejected",
                FormatException or ArgumentException => "notify.mailAddress",
                _ => "notify.mailConnection"
            });
        }
    }
}
