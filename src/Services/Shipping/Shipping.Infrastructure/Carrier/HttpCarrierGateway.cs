using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Common.Application;
using Polly;
using Shipping.Application.Carrier;
using Shipping.Domain.Shipments;

namespace Shipping.Infrastructure.Carrier;

/// <summary>The one place that knows the carrier's wire format (§3.1's anti-corruption layer).</summary>
internal sealed class HttpCarrierGateway(HttpClient http, CarrierMetrics metrics, TimeProvider clock) : ICarrierGateway
{
    private const string KeyHeader = "Idempotency-Key";

    // The details flat beside the street, as the order request and a saved address carry them (ADR-290).
    private sealed record AddressBody(
        string Line1,
        string? Line2,
        string City,
        string PostalCode,
        string Country,
        string? Apartment,
        string? Entrance,
        string? Floor,
        string? EntryCode,
        string? CourierComment,
        bool LeaveAtDoor,
        decimal? Latitude,
        decimal? Longitude);

    private sealed record BookBody(Guid ShipmentId, Guid OrderId, AddressBody Address);

    private sealed record BookAnswer(string Status, string? Reference, string? TrackingNumber, string? Code);

    private sealed record CancelAnswer(string Status, string? Code);

    // No link is declared, so "stores no URL" is the type's property: System.Text.Json drops what no member names.
    private sealed record EventAnswer(
        string? Id,
        string? Status,
        [property: JsonConverter(typeof(ZonedInstant))] DateTimeOffset? OccurredAt);

    private sealed record EventsAnswer(IReadOnlyList<EventAnswer>? Events);

    // System.Text.Json reads a time with no offset as this host's local one, so such a time is read as none.
    private sealed class ZonedInstant : JsonConverter<DateTimeOffset?>
    {
        public override DateTimeOffset? Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options) =>
            reader.TryGetDateTime(out DateTime read) && read.Kind != DateTimeKind.Unspecified
                ? reader.GetDateTimeOffset()
                : null;

        public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    public async Task<BookingResult> BookAsync(BookingRequest request, CancellationToken ct)
    {
        DeliveryAddress address = request.Address;
        DeliveryDetails details = address.Details;
        using HttpRequestMessage message = new(HttpMethod.Post, "v1/shipments")
        {
            Content = JsonContent.Create(
                new BookBody(
                    request.ShipmentId.Value,
                    request.OrderId.Value,
                    new AddressBody(
                        address.Line1,
                        address.Line2,
                        address.City,
                        address.PostalCode,
                        address.Country,
                        details.Apartment,
                        details.Entrance,
                        details.Floor,
                        details.EntryCode,
                        details.CourierComment,
                        details.LeaveAtDoor,
                        details.Latitude,
                        details.Longitude)))
        };
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        // Any status the wire format does not define is a fault, not an answer.
        if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.UnprocessableEntity))
            throw Unavailable($"The carrier answered a booking with {(int)response.StatusCode}.");

        BookAnswer? answer = await ReadAsync<BookAnswer>(response, "a booking", ct);

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            return answer is { Status: "refused", Code: { } code } &&
                ThirdPartyText.Recordable(code, CarrierLimits.MaxReasonLength)
                ? new BookingResult.Refused(code)
                : throw Unavailable("The carrier refused with a body that is not a refusal.");
        }

        // The reference is a later path segment (ADR-212). The tracking number reaches the customer, so it is held to
        // an alphabet that links nowhere (ADR-084).
        return answer is { Status: "booked", Reference: { } reference, TrackingNumber: { } tracking } &&
            ThirdPartyText.Recordable(reference, CarrierLimits.MaxReferenceLength) &&
            PathSegment.Holds(reference) &&
            ThirdPartyText.Recordable(tracking, CarrierLimits.MaxTrackingNumberLength) &&
            PlainReference.IsWellFormed(tracking)
            ? new BookingResult.Booked(reference, tracking)
            : throw Unavailable("The carrier booked with a body that is not a booking.");
    }

    public async Task<CancellationResult> CancelAsync(CancellationRequest request, CancellationToken ct)
    {
        using HttpRequestMessage message = new(
            HttpMethod.Post,
            $"v1/shipments/{Uri.EscapeDataString(request.Reference)}/cancel");
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Conflict))
            throw Unavailable($"The carrier answered a cancellation with {(int)response.StatusCode}.");

        CancelAnswer? answer = await ReadAsync<CancelAnswer>(response, "a cancellation", ct);

        // A body that contradicts its status is a fault: guessing would void a moving parcel or keep a cancelled one.
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return answer is { Status: "too_late" }
                ? new CancellationResult.TooLate()
                : throw Unavailable("The carrier answered 409 with a body that is not a refusal to cancel.");
        }

        return answer is { Status: "cancelled" }
            ? new CancellationResult.Cancelled()
            : throw Unavailable("The carrier answered 200 with a body that is not a cancellation.");
    }

    public async Task<IReadOnlyList<CarrierEvent>> GetEventsAsync(string reference, CancellationToken ct)
    {
        using HttpRequestMessage message = new(
            HttpMethod.Get,
            $"v1/shipments/{Uri.EscapeDataString(reference)}/events");

        using HttpResponseMessage response = await SendAsync(message, ct);

        // An answer, not a fault: the carrier has not heard of the booking before its first scan. Counted, because
        // a missing route answers the same and only a fleet of them, steadily, tells the two apart.
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            metrics.NotYetKnown();
            return [];
        }

        if (response.StatusCode != HttpStatusCode.OK)
            throw Unavailable($"The carrier answered an events read with {(int)response.StatusCode}.");

        EventsAnswer? answer = await ReadAsync<EventsAnswer>(response, "an events read", ct);

        if (answer?.Events is not { } page)
            throw Unavailable("The carrier answered an events read with a body that is not a page.");

        if (page.Count > CarrierHop.MaxEventsPerPage)
            throw Unavailable($"The carrier sent {page.Count} events on one page.");

        DateTimeOffset ceiling = clock.GetUtcNow() + CarrierHop.MaxClockSkew;

        return [.. page.Select(e => Translate(e, ceiling))];
    }

    private CarrierEvent Translate(EventAnswer answer, DateTimeOffset ceiling)
    {
        if (answer is not { Id: { } id, Status: { } status, OccurredAt: { } occurredAt } ||
            !ThirdPartyText.Recordable(id, CarrierLimits.MaxCarrierEventIdLength))
        {
            throw Unavailable("The carrier sent an event this adapter cannot key.");
        }

        // The page is refused whole: a stored instant ahead of the clock would outrank every real one for ever.
        if (occurredAt > ceiling)
            throw Unavailable("The carrier sent an event later than this clock allows.");

        return new CarrierEvent(id, Rank(status), occurredAt);
    }

    // A carrier adds statuses on its own schedule, so a word not agreed is Unrecognised and moves nothing.
    private static TrackingStatus Rank(string status) => status switch
    {
        "collected" => TrackingStatus.Collected,
        "in_transit" => TrackingStatus.InTransit,
        "delivered" => TrackingStatus.Delivered,
        _ => TrackingStatus.Unrecognised
    };

    private async Task<T?> ReadAsync<T>(HttpResponseMessage response, string act, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct);
        }
        // An undecodable charset surfaces as InvalidOperationException before the parser runs.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw Unavailable($"The carrier answered {act} with no JSON body.", e);
        }
    }

    // Counts an answer the pipeline passed but the adapter cannot read; the pipeline counts its own failures.
    // The message never quotes the body, as a carrier-supplied string in a log is the link rule one layer up.
    private CarrierUnavailableException Unavailable(string message, Exception? inner = null)
    {
        metrics.Unavailable();
        return inner is null ? new(message) : new(message, inner);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
    {
        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(message, ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new CarrierUnavailableException("The carrier did not answer within the budget.", e);
        }

        if (CarrierAttemptCounter.IsTransient(response.StatusCode))
        {
            HttpStatusCode status = response.StatusCode;
            response.Dispose();
            throw new CarrierUnavailableException($"The carrier answered {(int)status} after every retry.");
        }

        return response;
    }
}
