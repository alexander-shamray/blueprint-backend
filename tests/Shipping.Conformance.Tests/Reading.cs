using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shipping.Conformance.Tests;

/// <summary>One event a carrier listed.</summary>
public sealed record Event(string Id, string Status, DateTimeOffset OccurredAt);

/// <summary>What the protocol's document says of an answer's shape, each rule failing with its own sentence.</summary>
internal static partial class Reading
{
    public static void Expect(bool holds, string rule)
    {
        if (!holds)
            throw new ConformanceException(rule);
    }

    /// <summary>An answer of these two statuses, its <paramref name="unread"/> members text where given.</summary>
    public static void Answered(
        Answer answer,
        HttpStatusCode status,
        string stated,
        string act,
        params string[] unread)
    {
        Expect(
            answer.Status == status && answer.Text("status") == stated,
            $"{act} answered {(int)answer.Status} with status '{answer.Text("status")}', not {(int)status} {stated}.");

        foreach (string member in unread)
            Expect(
                !answer.Body!.Value.TryGetProperty(member, out JsonElement value) ||
                value.ValueKind is JsonValueKind.String or JsonValueKind.Null,
                $"{act} answered a {member} that is neither text nor null, and Shipping reads no such answer.");
    }

    /// <summary>A 201 to a booking; answers its reference and its tracking number.</summary>
    public static (string Reference, string TrackingNumber) Booked(Answer answer, string act)
    {
        Answered(answer, HttpStatusCode.Created, "booked", act, "code");
        string? reference = answer.Text("reference");
        Expect(
            Visible(reference, Figures.MaxReferenceLength) && reference is not ("." or ".."),
            $"{act} answered the reference '{reference}', which is not one path segment of visible characters within " +
            $"{Figures.MaxReferenceLength}.");
        string? number = answer.Text("trackingNumber");
        Expect(
            number is { Length: > 0 and <= Figures.MaxTrackingNumberLength } &&
            OneUnitEach(number) is var units && TrackingNumber().Match(units).Length == units.Length,
            $"{act} answered the tracking number '{number}', which is not letters and digits joined by hyphens, " +
            $"underscores and single spaces within {Figures.MaxTrackingNumberLength}.");

        return (reference!, number!);
    }

    /// <summary>A refusal of a booking: 422, <c>refused</c> and a code; answers the code.</summary>
    public static string Refused(Answer answer, string act)
    {
        Answered(answer, HttpStatusCode.UnprocessableEntity, "refused", act, "reference", "trackingNumber");
        string? code = answer.Text("code");
        Expect(
            Visible(code, Figures.MaxCodeLength),
            $"{act} was refused with the code '{code}', which is not one of visible characters within " +
            $"{Figures.MaxCodeLength}.");

        return code!;
    }

    /// <summary>The page an events read answered, each event in the document's shape; a 404 is an empty one.</summary>
    public static IReadOnlyList<Event> Page(Answer answer)
    {
        if (answer.Status == HttpStatusCode.NotFound)
            return [];

        Expect(
            answer.Status == HttpStatusCode.OK,
            $"An events read answered {(int)answer.Status}, neither 200 nor 404.");
        JsonElement events = default;
        Expect(
            answer.Body is { } body && body.TryGetProperty("events", out events) &&
            events.ValueKind == JsonValueKind.Array,
            "An events read answered no array of events.");

        Event[] page = [.. events.EnumerateArray().Select(Listed)];
        Expect(
            page.Length <= Figures.MaxEvents,
            $"An events read listed {page.Length} events, and Shipping reads {Figures.MaxEvents}.");
        Expect(
            page.DistinctBy(e => e.Id.TrimEnd(' ')).Count() == page.Length,
            "An events read listed two events under one id.");

        return page;
    }

    private static Event Listed(JsonElement listed)
    {
        Answer item = new(HttpStatusCode.OK, listed.ValueKind == JsonValueKind.Object ? listed : null);
        string? id = item.Text("id");
        Expect(
            Visible(id, Figures.MaxEventIdLength),
            $"An event has the id '{id}', which is not one of visible characters within {Figures.MaxEventIdLength}.");
        string? status = item.Text("status");
        Expect(status is not null, $"The event {id} has no status.");
        string? at = item.Text("occurredAt");
        DateTimeOffset occurredAt = default;
        Expect(
            at is not null && Zoned().IsMatch(at) &&
            listed.GetProperty("occurredAt").TryGetDateTimeOffset(out occurredAt),
            $"The event {id} occurred at '{at}', which is no date and time with its offset.");
        Expect(
            occurredAt <= DateTimeOffset.UtcNow + Figures.ClockSkew,
            $"The event {id} occurred at {at}, ahead of this clock by more than {Figures.ClockSkew}.");

        return new Event(id!, status!, occurredAt);
    }

    /// <summary>The text with one UTF-16 unit a character, which is all .NET's character classes read.</summary>
    private static string OneUnitEach(string text) =>
        string.Concat(text.EnumerateRunes().Select(rune => rune.IsBmp ? (char)rune.Value :
            Rune.IsLetterOrDigit(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.ModifierLetter ? 'x' : '.'));

    /// <summary>ADR-084's rule: text with no control, format, separator or unassigned character (ADR-386).</summary>
    private static bool Visible(string? text, int maxLength) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength &&
        text.EnumerateRunes().All(rune => Rune.GetUnicodeCategory(rune) is not
            (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or
                UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned));

    [GeneratedRegex(Figures.TrackingNumberPattern)]
    private static partial Regex TrackingNumber();

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex Zoned();
}
