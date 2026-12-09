using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Notifications.Application.Sms;
using Polly;

namespace Notifications.Infrastructure.Sms;

/// <summary>The client half of the SMS provider protocol: the one place that knows its wire format.</summary>
/// <remarks>No fault quotes a body, as the request's holds the number and an answer's may repeat it (§13.4).</remarks>
internal sealed class HttpSmsChannel(HttpClient http, SmsMetrics metrics, string provider) : ISmsChannel
{
    private sealed record SendBody(string To, string Text, DateTimeOffset ExpiresAt);

    private sealed record SendAnswer(string? Status);

    public async Task<SmsResult> SendAsync(OutboundSms message, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Put, $"v1/messages/{message.NotificationId:D}")
        {
            Content = JsonContent.Create(new SendBody(message.Number, message.Text, message.GiveUpAt))
        };

        using HttpResponseMessage response = await AskAsync(request, ct);
        int code = (int)response.StatusCode;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw Fault($"The SMS provider refused this host's key with {code}.", SmsFault.Credential);

        // A status the protocol does not define is a fault; a redirect lands here, since none is followed.
        if (response.StatusCode is not (HttpStatusCode.Accepted or HttpStatusCode.UnprocessableEntity))
            throw Fault($"The SMS provider answered a message with {code}.", SmsFault.Rejected);

        string? status = await StatusAsync(response, ct);

        return (response.StatusCode, status) switch
        {
            (HttpStatusCode.Accepted, "accepted") => new SmsResult.Accepted(),
            (HttpStatusCode.UnprocessableEntity, "refused") => new SmsResult.Refused(),
            _ => throw Fault($"The SMS provider answered {code} with a body that contradicts it.", SmsFault.Rejected)
        };
    }

    public async Task<SmsStatus> ReadAsync(Guid notificationId, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"v1/messages/{notificationId:D}");
        using HttpResponseMessage response = await AskAsync(request, ct);
        int code = (int)response.StatusCode;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw Fault($"The SMS provider refused this host's key with {code}.", SmsFault.Credential);

        // No status held, or a provider that serves no read (a 405 on a route it holds): its texts end Sent (ADR-294).
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            return SmsStatus.Awaited;

        if (response.StatusCode is not HttpStatusCode.OK)
            throw Fault($"The SMS provider answered a status read with {code}.", SmsFault.Rejected);

        // A word the protocol does not name is kept and changes nothing; a body with no word is a fault.
        return await StatusAsync(response, ct) switch
        {
            "delivered" => SmsStatus.Delivered,
            "failed" => SmsStatus.Failed,
            { Length: > 0 } => SmsStatus.Awaited,
            _ => throw Fault($"The SMS provider answered {code} with a body that contradicts it.", SmsFault.Rejected)
        };
    }

    private async Task<HttpResponseMessage> AskAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(request, ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new SmsUnavailableException("The SMS provider did not answer within the budget.", e);
        }

        if (!SmsAttempts.IsTransient(response.StatusCode))
            return response;

        // Counted by the attempt that met it.
        HttpStatusCode status = response.StatusCode;
        response.Dispose();
        throw new SmsUnavailableException(
            $"The SMS provider answered {(int)status} after every retry.",
            SmsFault.Transient);
    }

    // The parser's exception is dropped, as its message can quote the body (§13.4).
    private static async Task<string?> StatusAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<SendAnswer>(ct))?.Status;
        }
        // An undecodable charset surfaces as InvalidOperationException before the parser runs.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private SmsUnavailableException Fault(string message, SmsFault cause)
    {
        metrics.Unavailable(cause, provider);
        return new SmsUnavailableException(message, cause);
    }
}
