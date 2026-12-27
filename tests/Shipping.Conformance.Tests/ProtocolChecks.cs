using System.Diagnostics;
using System.Net;
using static Shipping.Conformance.Tests.Reading;

namespace Shipping.Conformance.Tests;

/// <summary>One rule of the protocol, named as a run reports it.</summary>
public sealed record ProtocolCheck(string Name, Func<Target, CancellationToken, Task> RunAsync);

/// <summary>
/// The neutral carrier protocol, version 1, as a carrier must serve it (ADR-275): each check is a rule of
/// <c>docs/protocols/carrier-v1.yaml</c> or of the README beside it, and none is the simulator's habit.
/// </summary>
public static class ProtocolChecks
{
    /// <summary>Every check, the list the suite runs on a carrier and its own tests run on a reference.</summary>
    public static readonly IReadOnlyList<ProtocolCheck> All =
    [
        new("a booking answers booked with a reference and a tracking number, and can be read", BookedAsync),
        new("a booking replayed under its key answers the same booking", BookingReplayedAsync),
        new("two shipments to one address are booked under two references", OwnReferenceAsync),
        new("a booking with a member the document does not name is booked", UnnamedMemberAsync),
        new("a refused booking answers 422 with a code, and the same when replayed", RefusedAsync),
        new("a booking without the carrier's key is refused, and is made once sent with it", RefusesKeyAsync),
        new("a cancellation answers cancelled, and the same when replayed", CancelledAsync),
        new("a cancellation of a parcel the carrier has answers too late, and the same when replayed", TooLateAsync),
        new("a parcel's events reach delivered, and each stays listed as it was", DeliveredAsync),
        new("a reference never given has no events", UnknownReferenceAsync)
    ];

    private static async Task BookedAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Booked) is not { } address)
            return;

        (string reference, _) = Booked(await target.Carrier.BookAsync(Offer.To(address), ct), "A booking");

        // Shipping's first read follows the booking at once, so it has to be answerable by then.
        Page(await target.Carrier.EventsAsync(reference, ct));
    }

    private static async Task BookingReplayedAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Booked) is not { } address)
            return;

        Offer offer = Offer.To(address);
        (string, string) first = Booked(await target.Carrier.BookAsync(offer, ct), "A booking");
        (string, string) again = Booked(await target.Carrier.BookAsync(offer, ct), "A booking replayed");

        Expect(first == again, $"A booking replayed under its key answered {again} after {first}.");
    }

    private static async Task OwnReferenceAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.OwnReference) || target.Address(Profile.Booked) is not { } address)
            return;

        (string first, _) = Booked(await target.Carrier.BookAsync(Offer.To(address), ct), "A booking");
        (string second, _) = Booked(await target.Carrier.BookAsync(Offer.To(address), ct), "Another's booking");

        Expect(first != second, $"Two shipments were both booked as {first}.");
    }

    private static async Task UnnamedMemberAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Booked) is not { } address)
            return;

        // What an optional member added to this version looks like to a carrier written before it.
        Booked(
            await target.Carrier.BookWithMemberAsync(Offer.To(address), "conformanceAddition", ct),
            "A booking with a member the document does not name");
    }

    private static async Task RefusedAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Refused) is not { } address)
            return;

        Offer offer = Offer.To(address);
        string first = Refused(await target.Carrier.BookAsync(offer, ct), "A booking");
        string again = Refused(await target.Carrier.BookAsync(offer, ct), "A refused booking replayed");

        Expect(first == again, $"A refused booking replayed under its key answered {again} after {first}.");
    }

    private static async Task RefusesKeyAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.RefusesKey) || target.Address(Profile.Booked) is not { } address)
            return;

        Offer offer = Offer.To(address);
        KeyRefused(await target.Carrier.BookWithKeyAsync(offer, null, ct), "A booking with no key");
        KeyRefused(
            await target.Carrier.BookWithKeyAsync(offer, $"unknown-{Guid.NewGuid():N}", ct),
            "A booking with a key never issued");

        // Under the same idempotency key, since a refusal of the bearer key is no answer to the booking.
        Booked(await target.Carrier.BookAsync(offer, ct), "A booking refused for its key and sent again with it");

        // A remembered answer holds the booking's reference, so it is no more anybody's than the booking was.
        KeyRefused(await target.Carrier.BookWithKeyAsync(offer, null, ct), "A booking made and repeated with no key");
    }

    private static async Task CancelledAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Booked) is not { } address)
            return;

        Offer offer = Offer.To(address);
        (string reference, _) = Booked(await target.Carrier.BookAsync(offer, ct), "A booking");

        foreach (string act in (string[])["A cancellation", "A cancellation replayed"])
        {
            Answered(
                await target.Carrier.CancelAsync(offer, reference, ct),
                HttpStatusCode.OK,
                "cancelled",
                act,
                "code");
        }
    }

    private static async Task TooLateAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.TooLate) is not { } address)
            return;

        Offer offer = Offer.To(address);
        (string reference, _) = Booked(await target.Carrier.BookAsync(offer, ct), "A booking");
        await UntilAsync(target, reference, "collected", ct);

        foreach (string act in (string[])["A cancellation of a collected parcel", "That cancellation replayed"])
        {
            Answered(
                await target.Carrier.CancelAsync(offer, reference, ct),
                HttpStatusCode.Conflict,
                "too_late",
                act,
                "code");
        }
    }

    private static async Task DeliveredAsync(Target target, CancellationToken ct)
    {
        if (target.Address(Profile.Delivered) is not { } address)
            return;

        (string reference, _) = Booked(await target.Carrier.BookAsync(Offer.To(address), ct), "A booking");
        IReadOnlyList<Event> delivered = await UntilAsync(target, reference, "delivered", ct);

        Kept(delivered, Page(await target.Carrier.EventsAsync(reference, ct)));
    }

    private static async Task UnknownReferenceAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.UnknownReferenceRule))
            return;

        string reference = target.Profile.UnknownReference ?? $"conformance_{Guid.NewGuid():N}";

        Expect(
            Page(await target.Carrier.EventsAsync(reference, ct)).Count == 0,
            $"An events read of {reference}, which the carrier never gave, listed events.");
    }

    private static void KeyRefused(Answer answer, string act) =>
        Expect(
            answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"{act} answered {(int)answer.Status}, neither 401 nor 403.");

    /// <summary>Reads a booking until it lists <paramref name="status"/>, each read held to the one before.</summary>
    private static async Task<IReadOnlyList<Event>> UntilAsync(
        Target target,
        string reference,
        string status,
        CancellationToken ct)
    {
        IReadOnlyList<Event> before = [];
        long since = Stopwatch.GetTimestamp();

        while (true)
        {
            IReadOnlyList<Event> page = Page(await target.Carrier.EventsAsync(reference, ct));
            Kept(before, page);
            if (page.Any(e => e.Status == status))
                return page;

            Expect(
                Stopwatch.GetElapsedTime(since) < target.Wait,
                $"{reference} listed no event with status {status} within {target.Wait}.");
            before = page;
            await Task.Delay(target.Pause, ct);
        }
    }

    private static void Kept(IReadOnlyList<Event> before, IReadOnlyList<Event> after)
    {
        foreach (Event listed in before)
            Expect(after.Contains(listed), $"The next events read did not list {listed} as the one before it did.");
    }
}
