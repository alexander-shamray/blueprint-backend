using System.Collections.Frozen;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Text;
using Notifications.Application.Mail;
using Polly;

namespace Notifications.Infrastructure.Mail;

/// <summary>The one place that speaks SMTP, and the platform's first output encoding.</summary>
/// <remarks>
/// A relay's exception can quote the mailbox, in its message or its reply, so none leaves this class with its
/// words: a fault becomes a <see cref="MailUnavailableException"/> naming the message, phase and reply code (§13.4).
/// </remarks>
internal sealed partial class SmtpMailChannel(
    IOptions<MailOptions> options,
    MailPipeline pipeline,
    MailMetrics metrics,
    TimeProvider clock) : IMailChannel
{
    /// <summary>§10.4's header, spelled here as this project does not reference <c>Common.Web</c>, its owner.</summary>
    internal const string CorrelationIdHeader = "X-Correlation-Id";

    // RFC 5321 section 4.5.3.1.3's path limit, less its angle brackets.
    private const int MaxMailboxLength = 254;

    private static readonly ParserOptions StrictAddresses = new()
    {
        AddressParserComplianceMode = RfcComplianceMode.Strict
    };

    /// <summary>The enhanced statuses of the recipient's address or mailbox, as subject.detail.</summary>
    /// <remarks>
    /// Bad mailbox, system or syntax, moved; undefined, disabled or full (RFC 3463); null MX (RFC 7505).
    /// <see cref="RefusesTheMailbox"/> leaves Postfix's sender X.1.0, routing X.4.x and Exchange's 5.4.1 to the relay.
    /// </remarks>
    private static readonly FrozenSet<string> MailboxStatuses =
        new[] { "1.1", "1.2", "1.3", "1.6", "1.10", "2.0", "2.1", "2.2" }.ToFrozenSet(StringComparer.Ordinal);

    private enum Phase
    {
        Connecting,
        LoggingIn,
        Sending
    }

    public async Task<MailResult> SendAsync(OutboundMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        RefuseUnsafeHeaders(mail);

        // Refused before any connection: a line break here would be a header of the customer's choosing.
        if (Mailbox(mail.Recipient) is not { } recipient)
            return new MailResult.Refused(MailRefusal.NotAMailbox);

        using MimeMessage message = Compose(mail, recipient);

        try
        {
            return await pipeline.Pipeline.ExecuteAsync(
                attempt => AttemptAsync(message, mail.MessageId, ct, attempt),
                ct);
        }
        // The pipeline's own refusals, an open circuit or a timeout, carry no word of the relay's.
        catch (ExecutionRejectedException e)
        {
            throw new MailUnavailableException(
                $"Message {mail.MessageId.LocalPart} was not sent: {e.GetType().Name}.",
                MailFault.Transient,
                smtpStatus: null);
        }
    }

    private async ValueTask<MailResult> AttemptAsync(
        MimeMessage message,
        MailMessageId id,
        CancellationToken caller,
        CancellationToken attempt)
    {
        // Validated at start (§15.4), so none of these is null here.
        MailOptions relay = options.Value;

        // Outside the try, so a host the validator should have stopped is a defect and not a counted retry.
        SecureSocketOptions socket = Socket(relay.Security);
        Phase phase = Phase.Connecting;
        using SmtpClient client = new();

        try
        {
            await client.ConnectAsync(relay.Host!, relay.Port!.Value, socket, attempt);

            phase = Phase.LoggingIn;
            if (relay.UserName is { Length: > 0 } userName && relay.Password is { Length: > 0 } password)
                await client.AuthenticateAsync(userName, password, attempt);

            phase = Phase.Sending;
            await client.SendAsync(new SendRequest(message), attempt);
        }
        // The caller's, or an attempt timeout before the send, which the pipeline converts, counts and may retry.
        catch (OperationCanceledException) when (caller.IsCancellationRequested || phase != Phase.Sending)
        {
            throw;
        }
        // MailKit wraps whatever ends a STARTTLS handshake, so its cancellation is unwrapped to be treated as above.
        catch (SslHandshakeException e)
            when (e.InnerException is OperationCanceledException && attempt.IsCancellationRequested)
        {
            caller.ThrowIfCancellationRequested();
            throw new OperationCanceledException(attempt);
        }
        catch (SmtpCommandException e) when (RefusesTheMailbox(e))
        {
            return new MailResult.Refused(MailRefusal.RecipientRefused);
        }
        catch (Exception e)
        {
            (MailFault cause, int? status) = Classify(e, phase);
            metrics.Unavailable(cause);

            string code = status is { } reply ? $" {reply}" : "";
            throw new MailUnavailableException(
                $"Message {id.LocalPart} met {Named(e)}{code} while {Describe(phase)}.",
                cause,
                status)
            {
                // Never a 421, which is the relay closing the channel in answer to whatever command came (RFC 5321).
                OfRecipient = cause == MailFault.Transient && e is SmtpCommandException
                {
                    ErrorCode: SmtpErrorCode.RecipientNotAccepted,
                    StatusCode: not SmtpStatusCode.ServiceNotAvailable
                }
            };
        }

        await QuitAsync(client, attempt);
        return new MailResult.Accepted();
    }

    private MimeMessage Compose(OutboundMail mail, MailboxAddress recipient)
    {
        // Every header is configuration, a checked value or the clock, so no rendered value reaches one.
        MailboxAddress from = MailboxAddress.Parse(options.Value.From!);
        TextPart body = new(TextFormat.Plain);
        body.SetText(Encoding.UTF8, mail.Body);

        MimeMessage message = new()
        {
            Subject = mail.Subject,
            Date = clock.GetUtcNow(),
            // The parser decodes an ACE domain, and a msg-id is ASCII (RFC 5322 section 3.6.4), so it is encoded back.
            MessageId = $"{mail.MessageId.LocalPart}@{new IdnMapping().GetAscii(from.Domain)}",
            Body = body
        };
        message.From.Add(from);
        message.To.Add(recipient);
        message.Headers.Add(HeaderId.ContentLanguage, string.Join(", ", mail.Languages));
        message.Headers.Add(CorrelationIdHeader, mail.CorrelationId.ToString("D"));

        return message;
    }

    // A subject takes no placeholder and the languages are the deployment's, so either failing is a defect upstream
    // rather than a stranger's input, and it throws rather than refusing a customer.
    private static void RefuseUnsafeHeaders(OutboundMail mail)
    {
        if (string.IsNullOrWhiteSpace(mail.Subject) || mail.Subject.Any(char.IsControl))
            throw new ArgumentException("A subject is one line of text.", nameof(mail));

        if (mail.Languages.Count == 0 || !mail.Languages.All(l => LanguageTag().IsMatch(l)))
            throw new ArgumentException("Each language is a BCP 47 tag.", nameof(mail));

        if (mail.CorrelationId == Guid.Empty)
            throw new ArgumentException("A message carries its event's correlation id.", nameof(mail));
    }

    // The parser's answer compared back to the input, so a display name, a comment or a second address is refused.
    // The parser decodes an ACE domain, so the input may equal either the parsed form or its IDN-encoded one.
    private static MailboxAddress? Mailbox(string recipient) =>
        !string.IsNullOrWhiteSpace(recipient) &&
        recipient.Length <= MaxMailboxLength &&
        !recipient.Any(char.IsControl) &&
        MailboxAddress.TryParse(StrictAddresses, recipient, out MailboxAddress? parsed) &&
        parsed is { Name: null or "", Route.Count: 0 } &&
        (string.Equals(parsed.Address, recipient, StringComparison.Ordinal) ||
            string.Equals(parsed.GetAddress(idnEncode: true), recipient, StringComparison.Ordinal))
            ? parsed
            : null;

    /// <summary>Whether a permanent answer to RCPT TO refuses the mailbox, rather than this deployment.</summary>
    /// <remarks>
    /// An enhanced status decides where the relay sends one, from <see cref="MailboxStatuses"/>; any other, a sender's
    /// 5.1.7 or a policy's 5.7.1 among them, is a fault <see cref="Classify"/> names. Without one, 550 to 553 do.
    /// </remarks>
    internal static bool RefusesTheMailbox(SmtpCommandException e)
    {
        if (e.ErrorCode != SmtpErrorCode.RecipientNotAccepted || (int)e.StatusCode < 500)
            return false;

        Match enhanced = EnhancedStatus().Match(e.Message);

        return enhanced.Success
            ? MailboxStatuses.Contains($"{enhanced.Groups["subject"].Value}.{enhanced.Groups["detail"].Value}")
            : (int)e.StatusCode is >= 550 and <= 553;
    }

    // No silent fallback: an unbound value is a host the validator should not have started.
    private static SecureSocketOptions Socket(MailSecurity? security) => security switch
    {
        MailSecurity.StartTls => SecureSocketOptions.StartTls,
        MailSecurity.None => SecureSocketOptions.None,
        _ => throw new InvalidOperationException($"{MailOptions.SecurityKey} reached the relay unvalidated.")
    };

    // A 4xx is the relay declining for now; a break mid-send leaves the message's fate unknown, so is never retried.
    // A failed AUTH's reply is the SmtpCommandException MailKit wraps, so its code is read there and never its words.
    private static (MailFault Cause, int? Status) Classify(Exception e, Phase phase) => e switch
    {
        AuthenticationException { InnerException: SmtpCommandException c } when (int)c.StatusCode < 500 =>
            (MailFault.Transient, (int)c.StatusCode),
        AuthenticationException { InnerException: SmtpCommandException c } => (MailFault.Credential, (int)c.StatusCode),
        SmtpCommandException c when (int)c.StatusCode < 500 => (MailFault.Transient, (int)c.StatusCode),
        SmtpCommandException c => (MailFault.Rejected, (int)c.StatusCode),
        SslHandshakeException { InnerException: IOException or SocketException or OperationCanceledException } =>
            (MailFault.Transient, null),
        SslHandshakeException => (MailFault.Tls, null),
        NotSupportedException when phase == Phase.Connecting => (MailFault.Tls, null),
        AuthenticationException or NotSupportedException when phase == Phase.LoggingIn => (MailFault.Credential, null),
        _ when phase == Phase.Sending => (MailFault.Unconfirmed, null),
        _ => (MailFault.Transient, null)
    };

    // Type names alone, the wrapped one's too, which tells a trust refusal from a reset without the relay's words.
    private static string Named(Exception e) =>
        e.InnerException is { } inner ? $"{e.GetType().Name} ({inner.GetType().Name})" : e.GetType().Name;

    private static string Describe(Phase phase) => phase switch
    {
        Phase.Connecting => "connecting",
        Phase.LoggingIn => "logging in",
        _ => "sending"
    };

    // The relay has answered the data with 250, so a QUIT that fails is no failed send.
    private static async Task QuitAsync(SmtpClient client, CancellationToken attempt)
    {
        try
        {
            await client.DisconnectAsync(quit: true, attempt);
        }
        catch (Exception e)
            when (e is IOException or SocketException or SmtpProtocolException or OperationCanceledException)
        {
        }
    }

    // \z, not $, which also matches before a final line feed.
    [GeneratedRegex(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z")]
    private static partial Regex LanguageTag();

    // RFC 3463's class.subject.detail at the start of the reply text, which MailKit keeps after the basic code.
    [GeneratedRegex(@"\A\s*5\.(?<subject>\d{1,3})\.(?<detail>\d{1,3})(?=\s|\z)")]
    private static partial Regex EnhancedStatus();
}
