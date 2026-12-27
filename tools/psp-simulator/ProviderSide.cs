using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PspSimulator;

/// <summary>A payment the simulator opened, as its request log holds the start and its answer.</summary>
public sealed record OpenedPayment(string Reference, long AmountMinor, string Currency, string Status);

/// <summary>A refund the simulator answered <c>accepted</c>, as its request log holds the request (ADR-258).</summary>
public sealed record AcceptedRefund(string Reference, Guid RefundId, long AmountMinor, string Currency);

/// <summary>
/// The provider's half that WireMock's mappings cannot be (ADR-249): it reads what the simulator opened from the
/// simulator's own log, reports a verdict on it signed, and pins the simulator's read of that payment to the verdict.
/// </summary>
public sealed class ProviderSide(HttpClient simulator, HttpClient payments, string channel, string secret)
{
    public const string Authorised = "authorised";
    public const string Declined = "declined";
    public const string ActionRequired = "action_required";
    public const string RefundSucceeded = "refund_succeeded";
    public const string RefundFailed = "refund_failed";

    private const string StartPath = "/v2/payments";
    private const string RefundsSegment = "/refunds";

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

            DateTime at = At(entry);
            if (found is null || at > newest)
                (found, newest) = (opened, at);
        }

        return found;
    }

    /// <summary>The accepted refund named <paramref name="refundId"/>; with none, the newest accepted.</summary>
    /// <remarks>ADR-258: one the console settled is found again, and Payments answers a second verdict 204.</remarks>
    public async Task<AcceptedRefund?> FindRefundAsync(Guid? refundId, CancellationToken ct)
    {
        using HttpResponseMessage response =
            await simulator.GetAsync(new Uri("__admin/requests", UriKind.Relative), ct);
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(ct);
        using JsonDocument log = await JsonDocument.ParseAsync(body, cancellationToken: ct);

        AcceptedRefund? found = null;
        DateTime newest = DateTime.MinValue;
        foreach (JsonElement entry in log.RootElement.EnumerateArray())
        {
            if (Accepted(entry) is not { } accepted || (refundId is not null && accepted.RefundId != refundId))
                continue;

            DateTime at = At(entry);
            if (found is null || at > newest)
                (found, newest) = (accepted, at);
        }

        return found;
    }

    /// <summary>An event id of the simulator's: one an event, and the same on each redelivery of it.</summary>
    public static string NewEventId() => "evt_sim_" + Guid.NewGuid().ToString("N");

    /// <summary>Sends the refund's verdict, signed, with the refund's own id and money (ADR-258).</summary>
    public Task<HttpStatusCode> ReportRefundAsync(AcceptedRefund refund, string kind, CancellationToken ct) =>
        ReportRefundAsync(refund, kind, NewEventId(), ct);

    /// <summary>The same under <paramref name="eventId"/>, so a sender left unanswered sends its event again.</summary>
    public async Task<HttpStatusCode> ReportRefundAsync(
        AcceptedRefund refund,
        string kind,
        string eventId,
        CancellationToken ct)
    {
        string body = NotificationSigner.Body(
            eventId,
            refund.Reference,
            kind,
            refund.AmountMinor,
            refund.Currency,
            $"\"refundId\":\"{refund.RefundId}\"");

        using HttpRequestMessage request = NotificationSigner.Request(channel, secret, body);
        using HttpResponseMessage response = await payments.SendAsync(request, ct);

        return response.StatusCode;
    }

    /// <summary>Makes a read of the refund's payment list it as settled, the rest of the read as it was.</summary>
    /// <remarks>ADR-258: the reconciliation loop then reads what the notification said, as at a provider.</remarks>
    public async Task PinRefundAsync(AcceptedRefund refund, string kind, CancellationToken ct)
    {
        using HttpResponseMessage current =
            await simulator.GetAsync(new Uri($"{StartPath.TrimStart('/')}/{refund.Reference}", UriKind.Relative), ct);
        current.EnsureSuccessStatusCode();
        await using Stream stream = await current.Content.ReadAsStreamAsync(ct);
        using JsonDocument was = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (was.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"A read of {refund.Reference} is not a payment.");

        using MemoryStream read = new();
        using (Utf8JsonWriter writer = new(read))
        {
            writer.WriteStartObject();
            foreach (JsonProperty member in was.RootElement.EnumerateObject())
            {
                if (member.Name != "refunds")
                    member.WriteTo(writer);
            }

            writer.WriteStartArray("refunds");
            if (was.RootElement.TryGetProperty("refunds", out JsonElement others)
                && others.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement other in others.EnumerateArray())
                {
                    if (Text(other, "refundId") != refund.RefundId.ToString())
                        other.WriteTo(writer);
                }
            }

            writer.WriteStartObject();
            writer.WriteString("refundId", refund.RefundId);
            writer.WriteString("status", kind == RefundSucceeded ? "succeeded" : "failed");
            writer.WriteNumber("amountMinor", refund.AmountMinor);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        await PinAsync(
            refund.Reference,
            $"A read of {refund.Reference} lists the refunds settled for it",
            Encoding.UTF8.GetString(read.ToArray()),
            ct);
    }

    /// <summary>Sends <paramref name="kind"/> for the payment, signed, and answers what Payments answered.</summary>
    public Task<HttpStatusCode> ReportAsync(
        OpenedPayment payment,
        string kind,
        string? reason,
        CancellationToken ct) =>
        ReportAsync(payment, kind, reason, NewEventId(), ct);

    /// <summary>The same under <paramref name="eventId"/>, so a sender left unanswered sends its event again.</summary>
    public async Task<HttpStatusCode> ReportAsync(
        OpenedPayment payment,
        string kind,
        string? reason,
        string eventId,
        CancellationToken ct)
    {
        string body = NotificationSigner.Body(
            eventId,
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

        await PinAsync(
            payment.Reference,
            $"A read of {payment.Reference} answers the verdict reported for it",
            Encoding.UTF8.GetString(read.ToArray()),
            ct);
    }

    // One mapping a reference, above the static ones, so the last pin of a payment replaces the one before.
    private async Task PinAsync(string reference, string title, string read, CancellationToken ct)
    {
        using MemoryStream mapping = new();
        using (Utf8JsonWriter writer = new(mapping))
        {
            writer.WriteStartObject();
            writer.WriteString("Guid", PinId(reference));
            writer.WriteString("Title", title);
            writer.WriteNumber("Priority", 0);
            writer.WriteStartObject("Request");
            writer.WriteStartObject("Path");
            writer.WriteStartArray("Matchers");
            writer.WriteStartObject();
            writer.WriteString("Name", "ExactMatcher");
            writer.WriteString("Pattern", $"{StartPath}/{reference}");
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
            writer.WriteString("Body", read);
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

    private static DateTime At(JsonElement entry) =>
        entry.GetProperty("Request").TryGetProperty("DateTime", out JsonElement stamp)
        && stamp.TryGetDateTime(out DateTime parsed)
            ? parsed
            : DateTime.MinValue;

    // A logged refund answered 202: the path's reference and the request's refund id and money.
    private static AcceptedRefund? Accepted(JsonElement entry)
    {
        if (!entry.TryGetProperty("Request", out JsonElement request)
            || !entry.TryGetProperty("Response", out JsonElement response)
            || Text(request, "Method") is not { } method
            || !method.Equals("POST", StringComparison.OrdinalIgnoreCase)
            || Text(request, "Path") is not { } path
            || !path.StartsWith(StartPath + "/", StringComparison.Ordinal)
            || !path.EndsWith(RefundsSegment, StringComparison.Ordinal)
            || StatusCode(response) != 202)
        {
            return null;
        }

        string reference = path[(StartPath.Length + 1)..^RefundsSegment.Length];
        using JsonDocument? sent = Body(request);
        if (reference.Length == 0 || reference.Contains('/', StringComparison.Ordinal) || sent is null
            || !sent.RootElement.TryGetProperty("refundId", out JsonElement id)
            || !id.TryGetGuid(out Guid refundId)
            || !sent.RootElement.TryGetProperty("amountMinor", out JsonElement amount)
            || !amount.TryGetInt64(out long amountMinor)
            || Text(sent.RootElement, "currency") is not { } currency)
        {
            return null;
        }

        return new AcceptedRefund(reference, refundId, amountMinor, currency);
    }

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
                    code.GetString(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int value) => value,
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
