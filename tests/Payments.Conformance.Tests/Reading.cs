using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Payments.Conformance.Tests;

/// <summary>What the protocol's document says of an answer's shape, each rule failing with its own sentence.</summary>
internal static class Reading
{
    private const int MaxText = 100;
    private const int MaxPayload = 2048;

    private static readonly string[] PaymentStatuses = ["pending", "authorised", "captured", "declined", "voided"];
    private static readonly string[] RefundStatuses = ["accepted", "succeeded", "failed"];

    public static void Expect(bool holds, string rule)
    {
        if (!holds)
            throw new ConformanceException(rule);
    }

    public static void Status(Answer answer, HttpStatusCode expected, string act) =>
        Expect(answer.Status == expected, $"{act} answered {(int)answer.Status}, not {(int)expected}.");

    /// <summary>A 201 to a start whose status is <paramref name="status"/>; answers the reference.</summary>
    public static string Opened(Answer answer, string status)
    {
        Status(answer, HttpStatusCode.Created, "A start");
        Expect(answer.Text("status") == status, $"A start answered status {answer.Text("status")}, not {status}.");
        string? reference = answer.Text("reference");
        Expect(
            reference is { Length: >= 1 and <= MaxText } && reference is not ("." or "..") && Visible(reference)
            && !reference.Contains('/', StringComparison.Ordinal),
            $"A start answered the reference '{reference}', which is not one path segment of visible characters.");

        return reference!;
    }

    /// <summary>A decline of <paramref name="act"/>: 402, <c>declined</c> and a code; answers the code.</summary>
    public static string Decline(Answer answer, string act)
    {
        Status(answer, HttpStatusCode.PaymentRequired, act);
        Expect(answer.Text("status") == "declined", $"{act} was declined with status {answer.Text("status")}.");
        string? code = answer.Text("code");
        Expect(
            code is { Length: >= 1 and <= MaxText } && Visible(code),
            $"{act} was declined with the code '{code}', which is not a code of visible characters.");

        return code!;
    }

    /// <summary>A 200 whose only stated status is <paramref name="status"/>.</summary>
    public static void Done(Answer answer, string status, string act)
    {
        Status(answer, HttpStatusCode.OK, act);
        Expect(answer.Text("status") == status, $"{act} answered status {answer.Text("status")}, not {status}.");
    }

    /// <summary>A read of <paramref name="reference"/> in the document's shape; answers its status.</summary>
    public static string View(Answer answer, string reference, string currency)
    {
        Status(answer, HttpStatusCode.OK, $"A read of {reference}");
        Expect(
            answer.Text("reference") == reference,
            $"A read of {reference} answered about '{answer.Text("reference")}'.");
        string? status = answer.Text("status");
        Expect(PaymentStatuses.Contains(status), $"A read of {reference} answered the status '{status}'.");
        Expect(
            answer.Number("authorisedMinor") >= 0 && answer.Number("capturedMinor") >= 0,
            $"A read of {reference} lacks authorisedMinor or capturedMinor, as whole numbers from zero.");
        Expect(
            answer.Text("currency") == currency,
            $"A read of {reference} answered in {answer.Text("currency")}, and it was opened in {currency}.");

        foreach (JsonElement refund in Refunds(answer))
        {
            Expect(
                refund.ValueKind == JsonValueKind.Object
                && refund.TryGetProperty("refundId", out JsonElement id) && id.TryGetGuid(out _)
                && refund.TryGetProperty("status", out JsonElement state)
                && RefundStatuses.Contains(state.GetString())
                && refund.TryGetProperty("amountMinor", out JsonElement amount)
                && amount.TryGetInt64(out long minor) && minor >= 0,
                $"A read of {reference} lists a refund the protocol does not define.");
        }

        return status!;
    }

    /// <summary>The status and amount the read lists for the refund, or null where it lists none.</summary>
    public static (string Status, long AmountMinor)? Refund(Answer read, Guid refundId)
    {
        foreach (JsonElement refund in Refunds(read))
        {
            if (refund.GetProperty("refundId").GetGuid() == refundId)
                return (refund.GetProperty("status").GetString()!, refund.GetProperty("amountMinor").GetInt64());
        }

        return null;
    }

    /// <summary>The action a start that waits on its payer names, and an expiry still ahead.</summary>
    public static void Action(Answer answer)
    {
        Expect(
            answer.Body is { } body
            && body.TryGetProperty("action", out JsonElement action)
            && action.ValueKind == JsonValueKind.Object
            && action.TryGetProperty("kind", out JsonElement kind)
            && kind.GetString() is "redirect" or "display"
            && action.TryGetProperty("payload", out JsonElement payload)
            && payload.GetString() is { Length: <= MaxPayload } text
            && !string.IsNullOrWhiteSpace(text)
            && (kind.GetString() == "display" || IsLink(text)),
            "A start that needs its payer names no action of kind display with a payload, or redirect with an " +
            "https address.");
        Expect(
            answer.Body is { } stated
            && stated.TryGetProperty("expiresAt", out JsonElement expires)
            && expires.TryGetDateTimeOffset(out DateTimeOffset at)
            && at > DateTimeOffset.UtcNow,
            "A start that needs its payer names no expiresAt still ahead.");
    }

    private static bool IsLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
        && address.Scheme == Uri.UriSchemeHttps
        && address.UserInfo.Length == 0;

    /// <summary>ADR-084's rule: text with no control, format, separator or unassigned character (ADR-386).</summary>
    public static bool Visible(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && !text.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.OtherNotAssigned);

    private static JsonElement[] Refunds(Answer answer) =>
        answer.Body is { } body && body.TryGetProperty("refunds", out JsonElement refunds)
        && refunds.ValueKind == JsonValueKind.Array
            ? [.. refunds.EnumerateArray()]
            : [];
}
