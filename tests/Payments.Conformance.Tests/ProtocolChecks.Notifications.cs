using System.Globalization;
using System.Net;
using System.Text.Json;
using static Payments.Conformance.Tests.Reading;

namespace Payments.Conformance.Tests;

/// <summary>What a channel sends back: the signed call of <c>docs/protocols/README.md</c> and its redelivery.</summary>
public static partial class ProtocolChecks
{
    private const string Authorised = "authorised";
    private const string Captured = "captured";
    private const string Declined = "declined";
    private const string RefundSucceeded = "refund_succeeded";
    private const string RefundFailed = "refund_failed";

    // The README's window, either side of the receiver's clock.
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(25);

    private static Task ApprovalNotifiedAsync(Target target, CancellationToken ct) =>
        ApprovedAsync(target, Fault.None, ct);

    private static Task DeclineNotifiedAsync(Target target, CancellationToken ct) =>
        VerdictAsync(target, Profile.ActionDeclined, Declined, Fault.None, ct);

    private static Task RefusedNotificationAsync(Target target, CancellationToken ct) =>
        target.Excused(Profile.RefusedRedelivery) ? Task.CompletedTask : ApprovedAsync(target, Fault.Refuse, ct);

    private static Task UnansweredNotificationAsync(Target target, CancellationToken ct) =>
        target.Excused(Profile.UnansweredRedelivery) ? Task.CompletedTask : ApprovedAsync(target, Fault.Drop, ct);

    // The document's holdBeforeCapture is false for a channel that charges in one step: its approval takes the money.
    private static async Task ApprovedAsync(Target target, Fault fault, CancellationToken ct)
    {
        bool holds = Stated(await target.Channel.CapabilitiesAsync(ct), "holdBeforeCapture") is not false;

        await VerdictAsync(target, Profile.ActionApproved, holds ? Authorised : Captured, fault, ct);
    }

    private static Task RefundSucceededAsync(Target target, CancellationToken ct) =>
        SettledAsync(target, Profile.RefundSucceeded, RefundSucceeded, "succeeded", ct);

    private static Task RefundFailedAsync(Target target, CancellationToken ct) =>
        SettledAsync(target, Profile.RefundFailed, RefundFailed, "failed", ct);

    private static async Task VerdictAsync(
        Target target,
        string scenario,
        string kind,
        Fault fault,
        CancellationToken ct)
    {
        if (target.Amount(scenario) is not { } amount)
            return;

        // Deliveries are held from before the start until the fault is armed for this payment's reference alone.
        DateTimeOffset since = DateTimeOffset.UtcNow;
        string reference;
        try
        {
            target.Listener.Await(fault);
            Answer answer = await target.Channel.StartAsync(Start.Of(amount), ct);
            reference = Opened(answer, "action_required");
            Action(answer);
        }
        catch
        {
            target.Listener.Disarm();
            throw;
        }

        target.Listener.Arm(fault, reference);

        await target.Driver.ReportAsync(reference, kind, ct);
        Delivery taken = await TakenAsync(target, reference, kind, since, ct);
        Notification(taken, target, reference, kind, amount, null);
        if (fault != Fault.None)
            Redelivered(target, reference, taken, fault);

        string read = View(await target.Channel.ReadAsync(reference, ct), reference, target.Profile.Currency);
        Expect(read == kind, $"A read of {reference} answered {read} after {kind} was notified for it.");
    }

    private static async Task SettledAsync(
        Target target,
        string scenario,
        string kind,
        string settled,
        CancellationToken ct)
    {
        if (target.Amount(scenario) is not { } amount)
            return;

        DateTimeOffset since = DateTimeOffset.UtcNow;
        target.Listener.Disarm();
        string reference = await CapturedAsync(target, amount, ct);
        Guid refund = Guid.CreateVersion7();
        string answered = Refunded(await target.Channel.RefundAsync(reference, refund, amount, ct), "A refund");
        Expect(
            answered == "accepted",
            $"The profile's {scenario} amount selected a refund answered {answered}, where it is to be accepted.");

        await target.Driver.SettleAsync(reference, refund, kind, ct);
        Notification(await TakenAsync(target, reference, kind, since, ct), target, reference, kind, amount, refund);

        Answer read = await target.Channel.ReadAsync(reference, ct);
        View(read, reference, target.Profile.Currency);
        Expect(
            Refund(read, refund) is { } listed && listed.Status == settled && listed.AmountMinor == amount,
            $"A read of {reference} does not list refund {refund} as {settled} with its {amount}.");
    }

    // The first signed request of this kind the listener answered 204; one the secret does not sign fails at once.
    private static async Task<Delivery> TakenAsync(
        Target target,
        string reference,
        string kind,
        DateTimeOffset since,
        CancellationToken ct)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow + target.Wait;
        while (true)
        {
            Expect(
                !target.Listener.Deliveries.Any(d => !d.Authentic && d.ReceivedAt >= since),
                "A request reached the notification route that the channel's secret does not sign, " +
                "or that carries a signature header more than once.");

            if (target.Listener.About(reference).FirstOrDefault(Taken) is { } taken)
                return taken;

            Expect(
                DateTimeOffset.UtcNow < until,
                $"No signed notification of {kind} for {reference} was taken within {target.Wait.TotalSeconds:0} s.");
            await Task.Delay(Poll, ct);
        }

        bool Taken(Delivery delivery) =>
            delivery.Answered == (int)HttpStatusCode.NoContent && delivery.Text("kind") == kind;
    }

    private static void Notification(
        Delivery delivery,
        Target target,
        string reference,
        string kind,
        long amount,
        Guid? refund)
    {
        Expect(
            delivery.Stamp is { Length: > 0 } stamp && stamp.All(char.IsAsciiDigit)
            && long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
            && (delivery.ReceivedAt - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() <= Window,
            $"A notification for {reference} is stamped '{delivery.Stamp}', not Unix seconds within five minutes.");
        Expect(delivery.Body is not null, $"A notification for {reference} is signed and is not a JSON object.");

        JsonElement body = delivery.Body!.Value;
        Expect(
            delivery.EventId is { Length: >= 1 and <= 100 } id && !char.IsWhiteSpace(id[^1]),
            $"A notification for {reference} carries the event id '{delivery.EventId}'.");
        Expect(
            body.TryGetProperty("amountMinor", out JsonElement money) && money.TryGetInt64(out long minor)
            && minor == amount && delivery.Text("currency") == target.Profile.Currency,
            $"A notification of {kind} for {reference} does not carry its {amount} {target.Profile.Currency}.");
        Expect(
            body.TryGetProperty("occurredAt", out JsonElement at) && at.TryGetDateTimeOffset(out _),
            $"A notification for {reference} carries no occurredAt that is a date and time.");
        // The document asks for refundId with the two refund kinds and reads reason with declined, and no more.
        Expect(
            refund is null
            || (body.TryGetProperty("refundId", out JsonElement named) && named.TryGetGuid(out Guid given)
                && given == refund),
            $"A notification of {kind} for {reference} does not name its refund {refund}.");
        Expect(
            kind != Declined
            || !body.TryGetProperty("reason", out JsonElement reason)
            || (reason.ValueKind == JsonValueKind.String && reason.GetString() is { Length: <= 100 } code
                && Visible(code)),
            $"A notification of {kind} for {reference} gives a reason that is not a code of visible characters.");
    }

    // The delivery the listener would not take, and the one it took: one event, by the id and by what it says.
    private static void Redelivered(Target target, string reference, Delivery taken, Fault fault)
    {
        int refusal = fault == Fault.Refuse ? (int)HttpStatusCode.Conflict : 0;
        Delivery? first = target.Listener.About(reference).FirstOrDefault(d => d.Answered == refusal);

        Expect(first is not null, $"The first notification for {reference} was not the one the listener turned away.");
        Expect(
            first!.EventId == taken.EventId,
            $"A notification for {reference} was sent again as {taken.EventId}, a new event beside {first.EventId}.");
        Expect(
            first.Text("kind") == taken.Text("kind") && first.Body?.GetProperty("amountMinor").GetRawText()
            == taken.Body?.GetProperty("amountMinor").GetRawText(),
            $"A notification for {reference} sent again under {taken.EventId} says something else.");
    }
}
