using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PspSimulator;

/// <summary>A payment the simulator opened, as its request log holds the start and its answer.</summary>
public sealed record OpenedPayment(string Reference, long AmountMinor, string Currency, string Status);

/// <summary>
/// The provider's half that WireMock's mappings cannot be (ADR-249): it reads what the simulator opened from the
/// simulator's own log, reports a verdict on it signed, and pins the simulator's read of that payment to the verdict.
/// </summary>
public sealed class ProviderSide(HttpClient simulator, HttpClient payments, string channel, string secret)
{
    public const string Authorised = "authorised";
    public const string Declined = "declined";
    public const string ActionRequired = "action_required";

    private const string StartPath = "/v2/payments";

    /// <summary>The start that answered <paramref name="reference"/>; with none, the newest waiting one.</summary>
    public async Task<OpenedPayment?> FindAsync(string? reference, CancellationToken ct)
    {
        using HttpResponseMessage response =
            await simulator.GetAsync(new Uri("__admin/requests", UriKind.Relative), ct);
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(ct);
        using JsonDocument log = await JsonDocument.ParseAsync(body, cancellationToken: ct);

        OpenedPayment? found = null;
        DateTime newest = DateTime.MinValue;
        foreach (JsonElement entry in log.RootElement.EnumerateArray())
        {
            if (Opened(entry) is not { } opened)
                continue;
            if (reference is null ? opened.Status != ActionRequired : opened.Reference != reference)
                continue;

            DateTime at = entry.GetProperty("Request").TryGetProperty("DateTime", out JsonElement stamp)
                && stamp.TryGetDateTime(out DateTime parsed)
                    ? parsed
                    : DateTime.MinValue;
            if (found is null || at > newest)
                (found, newest) = (opened, at);
        }

        return found;
    }

    /// <summary>Sends <paramref name="kind"/> for the payment, signed, and answers what Payments answered.</summary>
    public async Task<HttpStatusCode> ReportAsync(
        OpenedPayment payment,
        string kind,
        string? reason,
        CancellationToken ct)
    {
        string body = NotificationSigner.Body(
            "evt_sim_" + Guid.NewGuid().ToString("N"),
            payment.Reference,
            kind,
            payment.AmountMinor,
            payment.Currency,
            reason is null ? null : $"\"reason\":\"{JsonEncodedText.Encode(reason)}\"");

        using HttpRequestMessage request = NotificationSigner.Request(channel, secret, body);
        using HttpResponseMessage response = await payments.SendAsync(request, ct);

        return response.StatusCode;
    }

    /// <summary>Makes a read of the payment answer <paramref name="kind"/>, the last verdict sent winning.</summary>
    /// <remarks>ADR-249: a mapping above the static ones, keyed by the reference, so a second replaces it.</remarks>
    public async Task PinReadAsync(OpenedPayment payment, string kind, CancellationToken ct)
    {
        using MemoryStream read = new();
        using (Utf8JsonWriter writer = new(read))
        {
            writer.WriteStartObject();
            writer.WriteString("reference", payment.Reference);
            writer.WriteString("status", kind);
            writer.WriteNumber("authorisedMinor", kind == Authorised ? payment.AmountMinor : 0);
            writer.WriteNumber("capturedMinor", 0);
            writer.WriteString("currency", payment.Currency);
            writer.WriteStartArray("refunds");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        using MemoryStream mapping = new();
        using (Utf8JsonWriter writer = new(mapping))
        {
            writer.WriteStartObject();
            writer.WriteString("Guid", PinId(payment.Reference));
            writer.WriteString("Title", $"A read of {payment.Reference} answers the verdict reported for it");
            writer.WriteNumber("Priority", 0);
            writer.WriteStartObject("Request");
            writer.WriteStartObject("Path");
            writer.WriteStartArray("Matchers");
            writer.WriteStartObject();
            writer.WriteString("Name", "ExactMatcher");
            writer.WriteString("Pattern", $"{StartPath}/{payment.Reference}");
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteStartArray("Methods");
            writer.WriteStringValue("GET");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteStartObject("Response");
            writer.WriteNumber("StatusCode", 200);
            writer.WriteStartObject("Headers");
            writer.WriteString("Content-Type", "application/json");
            writer.WriteEndObject();
            writer.WriteString("Body", Encoding.UTF8.GetString(read.ToArray()));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        using ByteArrayContent content = new(mapping.ToArray());
        content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response =
            await simulator.PostAsync(new Uri("__admin/mappings", UriKind.Relative), content, ct);
        response.EnsureSuccessStatusCode();
    }

    private static Guid PinId(string reference) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(reference)).AsSpan(0, 16));

    // A logged start answered 201: the request's money and the answer's reference and status.
    private static OpenedPayment? Opened(JsonElement entry)
    {
        if (!entry.TryGetProperty("Request", out JsonElement request)
            || !entry.TryGetProperty("Response", out JsonElement response)
            || Text(request, "Method") is not { } method
            || !method.Equals("POST", StringComparison.OrdinalIgnoreCase)
            || Text(request, "Path") != StartPath
            || StatusCode(response) != 201)
        {
            return null;
        }

        using JsonDocument? sent = Body(request);
        using JsonDocument? answered = Body(response);
        if (sent is null || answered is null
            || !sent.RootElement.TryGetProperty("amountMinor", out JsonElement amount)
            || !amount.TryGetInt64(out long amountMinor)
            || Text(sent.RootElement, "currency") is not { } currency
            || Text(answered.RootElement, "reference") is not { } reference
            || Text(answered.RootElement, "status") is not { } status)
        {
            return null;
        }

        return new OpenedPayment(reference, amountMinor, currency, status);
    }

    // The log carries a body as text, or as parsed JSON when WireMock detected it as such.
    private static JsonDocument? Body(JsonElement message)
    {
        try
        {
            if (Text(message, "Body") is { } text)
                return JsonDocument.Parse(text);
            if (message.TryGetProperty("BodyAsJson", out JsonElement json) && json.ValueKind == JsonValueKind.Object)
                return JsonDocument.Parse(json.GetRawText());
        }
        catch (JsonException)
        {
            // A body that is not JSON is not a start this side can report on.
        }

        return null;
    }

    private static int? StatusCode(JsonElement response) =>
        response.TryGetProperty("StatusCode", out JsonElement code)
            ? code.ValueKind switch
            {
                JsonValueKind.Number when code.TryGetInt32(out int value) => value,
                JsonValueKind.String when int.TryParse(
                    code.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) => value,
                _ => null
            }
            : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
