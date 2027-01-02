using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Secrets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Graticula.Host.Notifications;

/// <summary>A mail as it is written.</summary>
/// <param name="To">The address.</param>
/// <param name="ToName">The name beside it, or null.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Text">The plain text.</param>
/// <param name="Html">The same as HTML.</param>
internal sealed record Mail(string To, string? ToName, string Subject, string Text, string Html);

/// <summary>A mail that was not taken, in words an administrator can use.</summary>
/// <param name="message">Why.</param>
/// <param name="again">Whether trying later may help.</param>
internal sealed class MailNotSentException(string message, bool again) : Exception(message)
{
    /// <summary>Whether trying later may help.</summary>
    public bool Again { get; } = again;
}

/// <summary>What sends a mail. The port of ADR-400 §5.1: no type of the library behind it is named outside its adapter.</summary>
internal interface IMailSender
{
    /// <summary>Hands a mail to the mail server.</summary>
    /// <exception cref="MailNotSentException">It was not taken.</exception>
    Task SendAsync(MailSettings settings, string organisation, Guid id, Mail mail, bool allowPrivate, CancellationToken cancellation);
}

/// <summary><see cref="IMailSender"/> over SMTP, by MailKit.</summary>
internal sealed class SmtpMailSender(SecretProtector protector) : IMailSender
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public async Task SendAsync(MailSettings settings, string organisation, Guid id, Mail mail, bool allowPrivate, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);

        try
        {
            using MimeMessage message = Compose(settings, organisation, id, mail);
            using Socket socket = await ConnectAsync(settings, allowPrivate, limit.Token).ConfigureAwait(false);

            // A revocation list is often out of reach from a server's network, and its absence would stop every mail.
            using SmtpClient client = new() { CheckCertificateRevocation = false, Timeout = (int)Patience.TotalMilliseconds };
            await client.ConnectAsync(socket, settings.Host, settings.Port, settings.Security switch
            {
                "tls" => SecureSocketOptions.SslOnConnect,
                "none" => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls,
            }, limit.Token).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(settings.User))
            {
                await client.AuthenticateAsync(settings.User, settings.Password(protector) ?? string.Empty, limit.Token).ConfigureAwait(false);
            }

            await client.SendAsync(message, limit.Token).ConfigureAwait(false);
            await client.DisconnectAsync(true, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new MailNotSentException($"The mail server did not finish in {Patience.TotalSeconds:0} seconds.", again: true);
        }
        catch (Exception failed) when (Said(failed) is { } said)
        {
            throw said;
        }
    }

    private static MimeMessage Compose(MailSettings settings, string organisation, Guid id, Mail mail)
    {
        MimeMessage message = new()
        {
            Subject = mail.Subject.ReplaceLineEndings(" "),
            Body = new BodyBuilder { TextBody = mail.Text, HtmlBody = mail.Html }.ToMessageBody(),
            // The same on every attempt, so a mail server that was asked twice can tell.
            MessageId = $"{id:N}@{settings.From[(settings.From.IndexOf('@', StringComparison.Ordinal) + 1)..]}",
        };
        message.From.Add(new MailboxAddress(settings.FromName ?? organisation, settings.From));
        message.To.Add(new MailboxAddress(mail.ToName ?? string.Empty, mail.To));
        // Nobody's out-of-office answer comes back (RFC 3834).
        message.Headers.Add("Auto-Submitted", "auto-generated");
        return message;
    }

    /// <summary>A connection to an address that was checked, and not to the name resolved again.</summary>
    private static async Task<Socket> ConnectAsync(MailSettings settings, bool allowPrivate, CancellationToken cancellation)
    {
        IPAddress[] addresses = IPAddress.TryParse(settings.Host.Trim('[', ']'), out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(settings.Host, cancellation).ConfigureAwait(false);

        if (addresses.Length == 0 || (!allowPrivate && Array.Exists(addresses, RemoteGeoParquetLocations.IsPrivate)))
        {
            throw new MailNotSentException(addresses.Length == 0
                ? "The mail server's name does not resolve."
                : "The mail server is on this server's own network. An organization may use one there only where the deployment sets Graticula:MailAllowPrivate.",
                again: false);
        }

        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            await socket.ConnectAsync(addresses, settings.Port, cancellation).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static MailNotSentException? Said(Exception failed) => failed switch
    {
        MailNotSentException said => said,
        SslHandshakeException => new("The connection could not be encrypted: the mail server's certificate is not trusted, or the port expects another kind of connection.", again: true),
        AuthenticationException => new("The mail server did not accept the user name and password.", again: false),
        ServiceNotAuthenticatedException => new("The mail server asks for a user name and password.", again: false),
        // 4xx is the server's own "later"; 5xx is its "no".
        SmtpCommandException command => new($"The mail server refused it: {(int)command.StatusCode} {Short(command.Message)}", again: (int)command.StatusCode < 500),
        NotSupportedException => new("The mail server does not offer STARTTLS on this port.", again: false),
        SecretProtectionException => new("The password was sealed with a key this server does not hold. Enter it again.", again: false),
        ProtocolException => new("What answered is not a mail server, or the port expects another kind of connection.", again: true),
        SocketException or System.IO.IOException => new(WebhookTargets.Said(failed), again: true),
        _ => null,
    };

    private static string Short(string text) => text.ReplaceLineEndings(" ") is { Length: > 300 } line ? line[..300] : text.ReplaceLineEndings(" ");
}
