using Common.Application;
using Common.Web;
using Payments.Application.Notifications.ApplyNotification;
using Payments.Application.Provider;

namespace Payments.Api.Endpoints;

/// <summary>ADR-236's ingress: where a channel reports what became of a payment.</summary>
/// <remarks>
/// ADR-236: anonymous at the HTTP layer, because the caller's proof is the channel's signature over the raw
/// body, which only the channel's port can read (ADR-234). Nothing here knows a signature scheme, and a
/// refusal never says why.
/// </remarks>
public static class NotificationEndpoints
{
    /// <summary>The most a notification's body may be; the protocol's own is a few hundred bytes.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public static void MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        app
            .MapPost("/v1/payments/notifications/{channel}", ReceiveAsync)
            .WithTags("Payments")
            .WithName("ReceivePaymentNotification")
            .AllowAnonymous()
            .RequireRateLimiting(NotificationRatePolicy.Name)

            // ADR-058: an event id is taken once, so a repeat converges on what the first delivery left.
            .RetrySafe(RetrySafety.Convergent);
    }

    private static async Task<IResult> ReceiveAsync(
        string channel,
        HttpContext http,
        IPaymentChannels channels,
        IDispatcher dispatcher,
        TimeProvider clock,
        NotificationMetrics metrics,
        CancellationToken ct)
    {
        string tag = NotificationRatePolicy.Tag(channels, http);

        if (await ReadBodyAsync(http.Request, ct) is not { } body)
        {
            metrics.Count(tag, NotificationMetrics.Refused);
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        ProviderNotification reported;
        try
        {
            // An unknown channel is refused as a bad signature is: which channels exist is not a caller's to learn.
            if (!channels.Holds(channel))
                throw new NotificationRejectedException(NotificationRejectedException.Signature);

            reported = channels.For(channel).ReadNotification(
                new ProviderNotificationRequest(body, Headers(http.Request)),
                clock.GetUtcNow());
        }
        catch (NotificationRejectedException)
        {
            metrics.Count(tag, NotificationMetrics.Refused);
            return Results.Unauthorized();
        }

        Result<NotificationVerdict> applied =
            await dispatcher.SendAsync(new ApplyNotificationCommand(channel, reported), ct);

        if (applied is { IsSuccess: true, Value: NotificationVerdict.Taken })
        {
            metrics.Count(tag, NotificationMetrics.Taken);
            return Results.NoContent();
        }

        // Start's answer is recorded in a unit of its own (ADR-235), so an event can overtake it: send it again.
        metrics.Count(tag, NotificationMetrics.UnknownReference);
        return Results.Conflict();
    }

    // Counted as it is read, since a length a caller states is a claim and a chunked body states none.
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes)
            return null;

        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];

        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
                return null;

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static Dictionary<string, IReadOnlyList<string>> Headers(HttpRequest request)
    {
        Dictionary<string, IReadOnlyList<string>> headers = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string name, Microsoft.Extensions.Primitives.StringValues values) in request.Headers)
            headers[name] = [.. values.OfType<string>()];

        return headers;
    }
}
