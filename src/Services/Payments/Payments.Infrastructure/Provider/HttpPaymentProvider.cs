using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application;
using Payments.Application.Provider;
using Polly;
using Polly.CircuitBreaker;

namespace Payments.Infrastructure.Provider;

/// <summary>The one place that knows the neutral protocol's wire format (§3.1's anti-corruption layer).</summary>
/// <remarks>Version 2, which <c>docs/protocols/payment-provider-v2.yaml</c> owns (ADR-234).</remarks>
internal sealed class HttpPaymentProvider(HttpClient http, ProviderMetrics metrics, PaymentChannelSettings channel)
    : IPaymentProvider
{
    private const string KeyHeader = "Idempotency-Key";
    private const string OrderToken = "{orderId}";

    private sealed record StartBody(
        Guid OrderId,
        Guid PayerId,
        long AmountMinor,
        string Currency,
        string? ReturnUrl,
        string? Description,
        string? Locale);

    private sealed record ActionAnswer(string? Kind, string? Payload);

    private sealed record PaymentAnswer(
        string? Status,
        string? Reference,
        string? Code,
        ActionAnswer? Action,
        DateTimeOffset? ExpiresAt);

    private sealed record AmountBody(long AmountMinor, string Currency);

    private sealed record RefundBody(Guid RefundId, long AmountMinor, string Currency, string Reason);

    private sealed record StatusAnswer(string? Status, string? Code);

    private sealed record CapabilitiesAnswer(
        bool? HoldBeforeCapture,
        bool? PartialCapture,
        bool? PartialRefund,
        bool? Void,
        bool? ReadByKey);

    private sealed record RefundView(Guid? RefundId, string? Status, long? AmountMinor);

    private sealed record PaymentView(
        string? Reference,
        string? Status,
        long? AuthorisedMinor,
        long? CapturedMinor,
        string? Currency,
        IReadOnlyList<RefundView>? Refunds);

    private sealed record NotificationBody(
        string? EventId,
        string? Reference,
        string? Kind,
        long? AmountMinor,
        string? Currency,
        DateTimeOffset? OccurredAt,
        Guid? RefundId,
        string? Reason);

    // An absent optional member is absent on the wire, never null: the protocol's document defines no null.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] PaymentStatuses =
    [
        ProviderPayment.Pending,
        ProviderPayment.Authorised,
        ProviderPayment.Captured,
        ProviderPayment.Declined,
        ProviderPayment.Voided
    ];

    private static readonly string[] RefundStatuses =
    [
        ProviderRefund.Accepted,
        ProviderRefund.Succeeded,
        ProviderRefund.Failed
    ];

    private static readonly string[] NotificationKinds =
    [
        ProviderNotification.Authorised,
        ProviderNotification.Captured,
        ProviderNotification.Declined,
        ProviderNotification.RefundSucceeded,
        ProviderNotification.RefundFailed
    ];

    public async Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Get, "v2/capabilities");
        using HttpResponseMessage response = await SendAsync(message, ct);

        if (response.StatusCode != HttpStatusCode.OK)
            throw Unavailable($"The provider answered a capabilities read with {(int)response.StatusCode}.");

        // Each of the four must be stated: one read as false by default would refuse commands the channel can
        // serve. The read by key is the protocol's optional one, and unstated is not offered (ADR-253).
        return await ReadAsync<CapabilitiesAnswer>(response, "a capabilities read", ct) is
        {
            HoldBeforeCapture: { } hold,
            PartialCapture: { } partialCapture,
            PartialRefund: { } partialRefund,
            Void: { } canVoid
        } answer
            ? new ProviderCapabilities(hold, partialCapture, partialRefund, canVoid, answer.ReadByKey ?? false)
            : throw Unavailable("The provider answered a capabilities read without every capability.");
    }

    public async Task<StartResult> StartAsync(StartRequest request, CancellationToken ct)
    {
        long amountMinor = ToMinor(request.Amount, request.Currency);
        string order = request.OrderId.ToString();

        using HttpRequestMessage message = new(HttpMethod.Post, "v2/payments")
        {
            Content = JsonContent.Create(
                new StartBody(
                    request.OrderId,
                    request.PayerId,
                    amountMinor,
                    request.Currency,
                    channel.ReturnUrl?.Replace(OrderToken, order, StringComparison.Ordinal),
                    channel.Description?.Replace(OrderToken, order, StringComparison.Ordinal),
                    channel.Locale),
                options: Web)
        };
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        // Any status the wire format does not define is a fault, not a verdict.
        if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.PaymentRequired))
            throw Unavailable($"The provider answered a start with {(int)response.StatusCode}.");

        PaymentAnswer? answer = await ReadAsync<PaymentAnswer>(response, "a start", ct);

        // A body that contradicts its status is a fault. An over-long value is refused here, not at the insert,
        // where it would leave money authorised with no PaymentAuthorised committed for it.
        if (response.StatusCode == HttpStatusCode.PaymentRequired)
        {
            return answer is { Status: "declined", Code: { } code } &&
                ThirdPartyText.Recordable(code, ProviderLimits.MaxReasonLength)
                ? new StartResult.Declined(code)
                : throw Unavailable("The provider declined with a body that is not a decline.");
        }

        // The reference is every later call's path segment (ADR-212).
        if (answer is not { Reference: { } reference } ||
            !ThirdPartyText.Recordable(reference, PaymentLimits.MaxReferenceLength) ||
            !PathSegment.Holds(reference))
        {
            throw Unavailable("The provider opened a payment with no usable reference.");
        }

        return answer switch
        {
            { Status: "authorised" } => new StartResult.Authorised(reference),
            { Status: "captured" } => new StartResult.Captured(reference),
            { Status: "action_required", Action: { } action, ExpiresAt: { } expiresAt }
                when Usable(action) =>
                new StartResult.ActionRequired(
                    reference,
                    new ProviderAction(action.Kind!, action.Payload!),
                    expiresAt),
            _ => throw Unavailable("The provider opened a payment with a body the protocol does not define.")
        };
    }

    public async Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Post, $"v2/payments/{Segment(request.Reference)}/capture")
        {
            Content = JsonContent.Create(
                new AmountBody(ToMinor(request.Amount, request.Currency), request.Currency))
        };
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PaymentRequired))
            throw Unavailable($"The provider answered a capture with {(int)response.StatusCode}.");

        StatusAnswer? answer = await ReadAsync<StatusAnswer>(response, "a capture", ct);

        if (response.StatusCode == HttpStatusCode.PaymentRequired)
            return new CaptureResult.Declined(Decline(answer, "a capture"));

        return answer is { Status: "captured" }
            ? new CaptureResult.Captured()
            : throw Unavailable("The provider answered a capture with a body that is not a capture.");
    }

    public async Task VoidAsync(VoidRequest request, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Post, $"v2/payments/{Segment(request.Reference)}/void");
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        // Only 200 with "voided" means the void happened; anything else would record a Refund before money moved.
        if (response.StatusCode != HttpStatusCode.OK)
            throw Unavailable($"The provider answered a void with {(int)response.StatusCode}.");

        StatusAnswer? answer = await ReadAsync<StatusAnswer>(response, "a void", ct);

        if (answer is not { Status: "voided" })
            throw Unavailable("The provider answered a void with a body that is not a void.");
    }

    public async Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Post, $"v2/payments/{Segment(request.Reference)}/refunds")
        {
            Content = JsonContent.Create(
                new RefundBody(
                    request.RefundId,
                    ToMinor(request.Amount, request.Currency),
                    request.Currency,
                    request.Reason))
        };
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        if (response.StatusCode is not
            (HttpStatusCode.Created or HttpStatusCode.Accepted or HttpStatusCode.PaymentRequired))
        {
            throw Unavailable($"The provider answered a refund with {(int)response.StatusCode}.");
        }

        StatusAnswer? answer = await ReadAsync<StatusAnswer>(response, "a refund", ct);

        // Status and body must agree, or "accepted" read as "succeeded" would publish a refund before money moved.
        return (response.StatusCode, answer?.Status) switch
        {
            (HttpStatusCode.Created, "succeeded") => new RefundResult.Succeeded(),
            (HttpStatusCode.Accepted, "accepted") => new RefundResult.Accepted(),
            (HttpStatusCode.PaymentRequired, _) => new RefundResult.Declined(Decline(answer, "a refund")),
            _ => throw Unavailable("The provider answered a refund with a body that is not its status.")
        };
    }

    public async Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Get, $"v2/payments/{Segment(reference)}");

        return await ViewAsync(message, reference, ct);
    }

    public async Task<ProviderPayment?> FindAsync(string key, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Get, $"v2/starts/{Segment(key)}");

        // No reference was asked for, so the one answered is whatever the channel gave the payment.
        return await ViewAsync(message, null, ct);
    }

    private async Task<ProviderPayment?> ViewAsync(HttpRequestMessage message, string? reference, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(message, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (response.StatusCode != HttpStatusCode.OK)
            throw Unavailable($"The provider answered a read with {(int)response.StatusCode}.");

        PaymentView? view = await ReadAsync<PaymentView>(response, "a read", ct);

        // The reference asked for, or the answer is about some other payment.
        if (view is not
            {
                Reference: { } answered,
                Status: { } status,
                AuthorisedMinor: >= 0 and { } authorised,
                CapturedMinor: >= 0 and { } captured,
                Currency: { } currency
            } ||
            (reference is not null && !string.Equals(answered, reference, StringComparison.Ordinal)) ||
            (reference is null &&
                !(ThirdPartyText.Recordable(answered, PaymentLimits.MaxReferenceLength) &&
                    PathSegment.Holds(answered))) ||
            !PaymentStatuses.Contains(status) ||
            !IsCurrencyCode(currency))
        {
            throw Unavailable("The provider answered a read with a body that is not this payment.");
        }

        List<ProviderRefund> refunds = [];
        foreach (RefundView refund in view.Refunds ?? [])
        {
            if (refund is not { RefundId: { } id, Status: { } refundStatus, AmountMinor: >= 0 and { } amount } ||
                !RefundStatuses.Contains(refundStatus))
            {
                throw Unavailable("The provider answered a read with a refund the protocol does not define.");
            }

            refunds.Add(new ProviderRefund(id, refundStatus, FromMinor(amount, currency)));
        }

        return new ProviderPayment(
            answered,
            status,
            FromMinor(authorised, currency),
            FromMinor(captured, currency),
            currency,
            refunds);
    }

    public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
        ReadSigned(request, channel, now);

    /// <summary>The protocol's notification, which a channel with no provider speaks alone (ADR-271).</summary>
    internal static ProviderNotification ReadSigned(
        ProviderNotificationRequest request,
        PaymentChannelSettings channel,
        DateTimeOffset now)
    {
        // Before the body is parsed: nothing unauthenticated reaches the parser.
        NotificationSignature.Verify(request, channel.NotificationSecrets, now);

        NotificationBody? body;
        try
        {
            body = JsonSerializer.Deserialize<NotificationBody>(request.Body.Span, Web);
        }
        catch (JsonException)
        {
            throw new NotificationRejectedException(NotificationRejectedException.Malformed);
        }

        return body is
        {
            EventId: { } eventId,
            Reference: { } reference,
            Kind: { } kind,
            AmountMinor: >= 0 and { } amount,
            Currency: { } currency,
            OccurredAt: { } occurredAt
        } &&
            ThirdPartyText.Recordable(eventId, PaymentLimits.MaxReferenceLength) &&
            // The log's key compares under SQL Server's padding, so "e " would repeat "e"; the protocol bars it.
            !char.IsWhiteSpace(eventId[^1]) &&
            ThirdPartyText.Recordable(reference, PaymentLimits.MaxReferenceLength) &&
            PathSegment.Holds(reference) &&
            NotificationKinds.Contains(kind) &&
            IsRefundKind(kind) == body.RefundId.HasValue &&
            IsCurrencyCode(currency) &&
            PaymentAmounts.Fits(FromMinor(amount, currency)) &&
            ReasonHolds(kind, body.Reason)
            ? new ProviderNotification(
                eventId,
                reference,
                kind,
                FromMinor(amount, currency),
                currency,
                occurredAt,
                body.RefundId,
                kind == ProviderNotification.Declined ? body.Reason : null)
            : throw new NotificationRejectedException(NotificationRejectedException.Malformed);
    }

    // Read with a decline alone, and held to what a synchronous decline's code is held to (ADR-084, ADR-241).
    private static bool ReasonHolds(string kind, string? reason) =>
        kind != ProviderNotification.Declined ||
        reason is null ||
        ThirdPartyText.Recordable(reason, ProviderLimits.MaxReasonLength);

    // A refund's notification names the refund, and no other kind does.
    private static bool IsRefundKind(string kind) =>
        kind is ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed;

    // The code's shape only: which codes exist is not this adapter's to know (ADR-067).
    private static bool IsCurrencyCode(string currency) =>
        currency.Length == 3 && currency.All(char.IsAsciiLetterUpper);

    private static bool Usable(ActionAnswer action) =>
        !string.IsNullOrWhiteSpace(action.Payload) &&
        action.Payload.Length <= ProviderLimits.MaxActionPayloadLength &&
        (action.Kind == ProviderAction.Display ||
         (action.Kind == ProviderAction.Redirect && IsLink(action.Payload)));

    // Opened by the customer's client, so it is https and carries no credential, as a fiscal receipt's link is.
    private static bool IsLink(string payload) =>
        Uri.TryCreate(payload, UriKind.Absolute, out Uri? parsed) &&
        parsed.Scheme == Uri.UriSchemeHttps &&
        parsed.UserInfo.Length == 0;

    private string Decline(StatusAnswer? answer, string act) =>
        answer is { Status: "declined", Code: { } code } &&
        ThirdPartyText.Recordable(code, ProviderLimits.MaxReasonLength)
            ? code
            : throw Unavailable($"The provider declined {act} with a body that is not a decline.");

    // A reference this service recorded passed the same rule on the way in; a caller's own is held to it here.
    private static string Segment(string reference) =>
        PathSegment.Holds(reference)
            ? Uri.EscapeDataString(reference)
            : throw new PaymentMismatchException("A provider reference that is no path segment cannot be called.");

    private async Task<T?> ReadAsync<T>(HttpResponseMessage response, string act, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Web, ct);
        }
        // An undecodable charset surfaces as InvalidOperationException before the parser runs.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw Unavailable($"The provider answered {act} with no JSON body.", e);
        }
    }

    // Counts an answer the pipeline passed but the adapter cannot read; the pipeline counts its own failures.
    private PaymentProviderUnavailableException Unavailable(string message, Exception? inner = null)
    {
        metrics.Unavailable(channel.Name);
        return inner is null ? new(message) : new(message, inner);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
    {
        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(message, ct);
        }
        // This channel's outage alone, so its message waits and the endpoint serves the others (ADR-247).
        catch (BrokenCircuitException e)
        {
            throw new PaymentChannelCircuitOpenException(channel.Name, e);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout or the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PaymentProviderUnavailableException("The provider did not answer within the budget.", e);
        }

        // A 409 is a key reused with different figures: a defect no retry fixes (§9.8).
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            response.Dispose();
            throw new PaymentMismatchException("The provider refused a reused idempotency key with different figures.");
        }

        if (ProviderAttemptCounter.IsTransient(response.StatusCode))
        {
            HttpStatusCode status = response.StatusCode;
            response.Dispose();
            throw new PaymentProviderUnavailableException($"The provider answered {(int)status} after every retry.");
        }

        return response;
    }

    // PaymentAmounts', so this and the mapper's refusal cannot disagree.
    private static long ToMinor(decimal amount, string currency) =>
        PaymentAmounts.ToMinorUnits(amount, currency) ??
        throw new PaymentMismatchException($"An amount of {amount} {currency} is no whole number of minor units.");

    private static decimal FromMinor(long minor, string currency) => PaymentAmounts.FromMinorUnits(minor, currency);
}
