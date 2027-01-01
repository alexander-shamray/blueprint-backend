using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Payments.Conformance.Tests;

/// <summary>What a channel answered: its status, and its body where that is a JSON object.</summary>
public sealed record Answer(HttpStatusCode Status, JsonElement? Body)
{
    /// <summary>The member's text, or null where the body has none.</summary>
    public string? Text(string name) =>
        Body is { } body && body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The member's whole number, or null where the body has none.</summary>
    public long? Number(string name) =>
        Body is { } body && body.TryGetProperty(name, out JsonElement value) && value.TryGetInt64(out long number)
            ? number
            : null;
}

/// <summary>The figures that open a payment, kept so a replay sends the same ones.</summary>
public sealed record Start(string Key, Guid OrderId, Guid PayerId, long AmountMinor)
{
    public static Start Of(long amountMinor)
    {
        Guid order = Guid.CreateVersion7();

        // The shape of Payments' own key (docs/protocols/payment-provider.md, Its keys).
        return new Start($"start:{order}", order, Guid.CreateVersion7(), amountMinor);
    }
}

/// <summary>
/// The caller's half of the neutral protocol, written from <c>docs/protocols/payment-provider-v2.yaml</c> and
/// not from the adapter, so the suite and the adapter are two readings of one document (ADR-259).
/// </summary>
public sealed class ChannelClient(HttpClient http, string apiKey, string currency)
{
    private const string KeyHeader = "Idempotency-Key";

    public Task<Answer> CapabilitiesAsync(CancellationToken ct) => SendAsync(HttpMethod.Get, "v2/capabilities", ct);

    public Task<Answer> StartAsync(Start start, CancellationToken ct) =>
        SendAsync(
            HttpMethod.Post,
            "v2/payments",
            ct,
            start.Key,
            $"{{\"orderId\":\"{start.OrderId}\",\"payerId\":\"{start.PayerId}\"," +
            $"\"amountMinor\":{Minor(start.AmountMinor)},\"currency\":\"{currency}\"}}");

    public Task<Answer> ReadAsync(string reference, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"v2/payments/{Segment(reference)}", ct);

    public Task<Answer> FindAsync(string key, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"v2/starts/{Segment(key)}", ct);

    public Task<Answer> CaptureAsync(string reference, string key, long amountMinor, CancellationToken ct) =>
        SendAsync(
            HttpMethod.Post,
            $"v2/payments/{Segment(reference)}/capture",
            ct,
            key,
            $"{{\"amountMinor\":{Minor(amountMinor)},\"currency\":\"{currency}\"}}");

    public Task<Answer> VoidAsync(string reference, string key, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"v2/payments/{Segment(reference)}/void", ct, key);

    public Task<Answer> RefundAsync(string reference, Guid refundId, long amountMinor, CancellationToken ct) =>
        RefundAsync(reference, $"refund:{refundId}", refundId, amountMinor, ct);

    public Task<Answer> RefundAsync(
        string reference,
        string key,
        Guid refundId,
        long amountMinor,
        CancellationToken ct) =>
        SendAsync(
            HttpMethod.Post,
            $"v2/payments/{Segment(reference)}/refunds",
            ct,
            key,
            $"{{\"refundId\":\"{refundId}\",\"amountMinor\":{Minor(amountMinor)},\"currency\":\"{currency}\"," +
            "\"reason\":\"conformance\"}");

    private async Task<Answer> SendAsync(
        HttpMethod method,
        string path,
        CancellationToken ct,
        string? key = null,
        string? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (key is not null)
            request.Headers.Add(KeyHeader, key);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new ConformanceException($"{method} {path} was not answered: {e.Message}");
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);

            return new Answer(response.StatusCode, Object(text));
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

    private static string Minor(long amount) => amount.ToString(CultureInfo.InvariantCulture);

    private static string Segment(string value) => Uri.EscapeDataString(value);
}
