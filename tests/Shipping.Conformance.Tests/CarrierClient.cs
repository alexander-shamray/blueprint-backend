using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shipping.Conformance.Tests;

/// <summary>What a carrier answered: its status, and its body where that is a JSON object.</summary>
public sealed record Answer(HttpStatusCode Status, JsonElement? Body)
{
    /// <summary>The member's text, or null where the body has none.</summary>
    public string? Text(string name) =>
        Body is { } body && body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>One shipment offered for booking, kept so a replay sends the same body.</summary>
public sealed record Offer(Guid ShipmentId, Guid OrderId, Address Address)
{
    // The shapes of Shipping's own keys (docs/protocols/README.md, Changing a key).
    public string BookingKey => $"book:{ShipmentId}";

    public string CancellationKey => $"cancel:{ShipmentId}";

    public static Offer To(Address address) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), address);
}

/// <summary>
/// The caller's half of the neutral protocol, written from <c>docs/protocols/carrier-v1.yaml</c> and not from the
/// adapter, so the suite and the adapter are two readings of one document (ADR-275).
/// </summary>
public sealed class CarrierClient(HttpClient http, string apiKey)
{
    private const string BookingPath = "v1/shipments";

    /// <summary>A client with the limits the document says Shipping calls with, and no redirect followed.</summary>
    public static HttpClient Http(Uri address) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = address,
            Timeout = Figures.RequestTimeout,
            MaxResponseContentBufferSize = Figures.MaxAnswerBytes
        };

    public Task<Answer> BookAsync(Offer offer, CancellationToken ct) => BookWithKeyAsync(offer, apiKey, ct);

    /// <summary>The same booking with another bearer key in place of the carrier's, or with none.</summary>
    public Task<Answer> BookWithKeyAsync(Offer offer, string? otherApiKey, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, BookingPath, otherApiKey, ct, offer.BookingKey, Body(offer));

    /// <summary>The same booking with a member the document does not name.</summary>
    public Task<Answer> BookWithMemberAsync(Offer offer, string member, CancellationToken ct)
    {
        JsonObject body = Body(offer);
        body[member] = true;

        return SendAsync(HttpMethod.Post, BookingPath, apiKey, ct, offer.BookingKey, body);
    }

    public Task<Answer> CancelAsync(Offer offer, string reference, CancellationToken ct) =>
        SendAsync(
            HttpMethod.Post,
            $"{BookingPath}/{Uri.EscapeDataString(reference)}/cancel",
            apiKey,
            ct,
            offer.CancellationKey);

    public Task<Answer> EventsAsync(string reference, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"{BookingPath}/{Uri.EscapeDataString(reference)}/events", apiKey, ct);

    private static JsonObject Body(Offer offer) => new()
    {
        ["shipmentId"] = offer.ShipmentId,
        ["orderId"] = offer.OrderId,
        ["address"] = new JsonObject
        {
            ["line1"] = offer.Address.Line1,
            ["line2"] = offer.Address.Line2,
            ["city"] = offer.Address.City,
            ["postalCode"] = offer.Address.PostalCode,
            ["country"] = offer.Address.Country,
            // Every optional member the document names, so a carrier that refuses one fails here (ADR-275, ADR-290).
            ["apartment"] = "12",
            ["entrance"] = "3",
            ["floor"] = "2",
            ["entryCode"] = "4521",
            ["courierComment"] = "Ring twice",
            ["leaveAtDoor"] = false,
            ["latitude"] = 43.238949m,
            ["longitude"] = 76.945465m
        }
    };

    private async Task<Answer> SendAsync(
        HttpMethod method,
        string path,
        string? bearer,
        CancellationToken ct,
        string? key = null,
        JsonObject? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, ct);

            return new Answer(response.StatusCode, Object(await response.Content.ReadAsStringAsync(ct)));
        }
        // The timeout is the client's own cancellation, and an answer over the limit an HttpRequestException.
        catch (Exception e) when (e is HttpRequestException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ConformanceException($"{method} {path} got no answer Shipping would read: {e.Message}");
        }
    }

    private static JsonElement? Object(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);

            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            // No body, or one that is not JSON: a check that needs a member then says which is missing.
            return null;
        }
    }
}
