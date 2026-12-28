using System.Net;
using System.Text.Json;
using static Payments.Conformance.Tests.Reading;

namespace Payments.Conformance.Tests;

/// <summary>One rule of the protocol, named as a run reports it.</summary>
public sealed record ProtocolCheck(string Name, Func<Target, CancellationToken, Task> RunAsync);

/// <summary>
/// The neutral payment protocol, version 2, as a channel must serve it (ADR-259): each check is a rule of
/// <c>docs/protocols/payment-provider-v2.yaml</c> or of the README beside it, and none is the simulator's habit.
/// </summary>
public static partial class ProtocolChecks
{
    /// <summary>Every check, the list the suite runs on a channel and its own tests run on a reference.</summary>
    public static readonly IReadOnlyList<ProtocolCheck> All =
    [
        new("capabilities state the four a channel must", CapabilitiesAsync),
        new("a start answers authorised with a reference a path carries, and its read agrees", AuthorisedAsync),
        new("a start replayed under its key answers the same payment", StartReplayedAsync),
        new("a start replayed for a payer erased since answers the same payment", ErasedPayerAsync),
        new("a declined start answers 402 with a code, and the same when replayed", DeclinedAsync),
        new("a one-step start answers captured, and its read agrees", OneStepAsync),
        new("a start that needs its payer names an action, reads pending and can be voided", UnansweredAsync),
        new("a read of a reference never given answers 404", UnknownReferenceAsync),
        new("a void answers voided, and the same when replayed", VoidAsync),
        new("a capture answers captured, and the same when replayed", CaptureAsync),
        new("a refund answers succeeded or accepted, and the same when replayed", RefundAsync),
        new("a read follows what was opened, captured, refunded and voided", ReadFollowsWritesAsync),
        new("a key reused with other figures is refused with 409", KeyReuseAsync),
        new("a start key never used finds nothing", UnknownKeyAsync),
        new("a start is found under its key", FindByKeyAsync),
        new("an approval is notified signed with the payment's money, and the read agrees", ApprovalNotifiedAsync),
        new("a decline is notified signed, and the read agrees", DeclineNotifiedAsync),
        new("a notification refused with 409 is sent again as the same event", RefusedNotificationAsync),
        new("a notification left unanswered is sent again as the same event", UnansweredNotificationAsync),
        new("an accepted refund that succeeds is notified with its id, and the read lists it", RefundSucceededAsync),
        new("an accepted refund that fails is notified with its id, and the read lists it", RefundFailedAsync)
    ];

    private static async Task CapabilitiesAsync(Target target, CancellationToken ct)
    {
        Answer answer = await target.Channel.CapabilitiesAsync(ct);

        Status(answer, HttpStatusCode.OK, "A capabilities read");
        foreach (string capability in (string[])["holdBeforeCapture", "partialCapture", "partialRefund", "void"])
            Expect(Stated(answer, capability) is not null, $"A capabilities read does not state {capability}.");
        Expect(
            answer.Body is not { } body || !body.TryGetProperty("readByKey", out _)
            || Stated(answer, "readByKey") is not null,
            "A capabilities read states readByKey as something other than true or false.");
    }

    private static async Task AuthorisedAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount)
            return;

        string reference = Opened(await target.Channel.StartAsync(Start.Of(amount), ct), "authorised");

        string read = View(await target.Channel.ReadAsync(reference, ct), reference, target.Profile.Currency);
        Expect(read == "authorised", $"A read of a payment just authorised answered {read}.");
    }

    private static async Task StartReplayedAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount)
            return;

        Start start = Start.Of(amount);
        string first = Opened(await target.Channel.StartAsync(start, ct), "authorised");
        string again = Opened(await target.Channel.StartAsync(start, ct), "authorised");

        Expect(first == again, $"A start replayed under its key opened {again} beside {first}.");
    }

    private static async Task ErasedPayerAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount)
            return;

        Start start = Start.Of(amount);
        string first = Opened(await target.Channel.StartAsync(start, ct), "authorised");
        string again = Opened(await target.Channel.StartAsync(start with { PayerId = Guid.Empty }, ct), "authorised");

        Expect(first == again, $"A start replayed for a payer erased since opened {again} beside {first}.");
    }

    private static async Task DeclinedAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Declined) is not { } amount)
            return;

        Start start = Start.Of(amount);
        string first = Decline(await target.Channel.StartAsync(start, ct), "A start");
        string again = Decline(await target.Channel.StartAsync(start, ct), "A start replayed");

        Expect(first == again, $"A declined start replayed under its key answered {again} after {first}.");
    }

    private static async Task OneStepAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Captured) is not { } amount)
            return;

        string reference = Opened(await target.Channel.StartAsync(Start.Of(amount), ct), "captured");

        string read = View(await target.Channel.ReadAsync(reference, ct), reference, target.Profile.Currency);
        Expect(read == "captured", $"A read of a payment taken in one step answered {read}.");
    }

    private static async Task UnansweredAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.ActionUnanswered) is not { } amount)
            return;

        Start start = Start.Of(amount);
        Answer answer = await target.Channel.StartAsync(start, ct);
        string reference = Opened(answer, "action_required");
        Action(answer);

        string read = View(await target.Channel.ReadAsync(reference, ct), reference, target.Profile.Currency);
        Expect(read == "pending", $"A read of a payment that waits on its payer answered {read}.");
        Expect(
            target.Listener.About(reference).Count == 0,
            $"A verdict was notified for {reference}, which the profile says is never answered.");

        if (await OffersAsync(target, "void", ct))
            Done(await target.Channel.VoidAsync(reference, $"void:{start.OrderId}", ct), "voided", "A void");
    }

    private static async Task UnknownReferenceAsync(Target target, CancellationToken ct)
    {
        string reference = target.Profile.UnknownReference ?? $"conformance_unknown_{Guid.NewGuid():N}";

        Status(await target.Channel.ReadAsync(reference, ct), HttpStatusCode.NotFound, $"A read of {reference}");
    }

    private static async Task VoidAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount || !await OffersAsync(target, "void", ct))
            return;

        Start start = Start.Of(amount);
        string reference = Opened(await target.Channel.StartAsync(start, ct), "authorised");

        Done(await target.Channel.VoidAsync(reference, $"void:{start.OrderId}", ct), "voided", "A void");
        Done(await target.Channel.VoidAsync(reference, $"void:{start.OrderId}", ct), "voided", "A void replayed");
    }

    private static async Task CaptureAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount)
            return;

        Start start = Start.Of(amount);
        string reference = Opened(await target.Channel.StartAsync(start, ct), "authorised");
        string key = $"capture:{start.OrderId}";

        Done(await target.Channel.CaptureAsync(reference, key, amount, ct), "captured", "A capture");
        Done(await target.Channel.CaptureAsync(reference, key, amount, ct), "captured", "A capture replayed");
    }

    private static async Task RefundAsync(Target target, CancellationToken ct)
    {
        if (target.Amount(Profile.Authorised) is not { } amount)
            return;

        string reference = await CapturedAsync(target, amount, ct);
        Guid refund = Guid.CreateVersion7();

        string first = Refunded(await target.Channel.RefundAsync(reference, refund, amount, ct), "A refund");
        string again = Refunded(await target.Channel.RefundAsync(reference, refund, amount, ct), "A refund replayed");

        Expect(first == again, $"A refund replayed under its key answered {again} after {first}.");
    }

    private static async Task ReadFollowsWritesAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.ReadFollowsWrites) || target.Amount(Profile.Authorised) is not { } amount)
            return;

        string currency = target.Profile.Currency;
        Start start = Start.Of(amount);
        string reference = Opened(await target.Channel.StartAsync(start, ct), "authorised");
        Answer opened = await target.Channel.ReadAsync(reference, ct);
        View(opened, reference, currency);
        Expect(
            opened.Number("authorisedMinor") == amount && opened.Number("capturedMinor") == 0,
            $"A read of {amount} authorised answered {opened.Number("authorisedMinor")} authorised and " +
            $"{opened.Number("capturedMinor")} captured.");

        string capture = $"capture:{start.OrderId}";
        Done(await target.Channel.CaptureAsync(reference, capture, amount, ct), "captured", "A capture");
        Answer captured = await target.Channel.ReadAsync(reference, ct);
        Expect(
            View(captured, reference, currency) == "captured" && captured.Number("capturedMinor") == amount,
            $"A read after a capture of {amount} answered {captured.Text("status")} and " +
            $"{captured.Number("capturedMinor")} captured.");

        Guid refund = Guid.CreateVersion7();
        string answered = Refunded(await target.Channel.RefundAsync(reference, refund, amount, ct), "A refund");
        Answer refunded = await target.Channel.ReadAsync(reference, ct);
        View(refunded, reference, currency);
        Expect(
            Refund(refunded, refund) is { } listed && listed.AmountMinor == amount
            && (answered == "accepted" || listed.Status == "succeeded"),
            $"A read after a refund answered {answered} does not list it so, with its {amount}.");

        if (!await OffersAsync(target, "void", ct))
            return;

        Start other = Start.Of(amount);
        string released = Opened(await target.Channel.StartAsync(other, ct), "authorised");
        Done(await target.Channel.VoidAsync(released, $"void:{other.OrderId}", ct), "voided", "A void");
        string read = View(await target.Channel.ReadAsync(released, ct), released, currency);
        Expect(read == "voided", $"A read after a void answered {read}.");
    }

    private static async Task KeyReuseAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.KeyReuse) || target.Amount(Profile.Authorised) is not { } amount)
            return;

        Start start = Start.Of(amount);
        string reference = Opened(await target.Channel.StartAsync(start, ct), "authorised");
        Status(
            await target.Channel.StartAsync(start with { PayerId = Guid.CreateVersion7() }, ct),
            HttpStatusCode.Conflict,
            "A start under a key used for another payer");

        string capture = $"capture:{start.OrderId}";
        Done(await target.Channel.CaptureAsync(reference, capture, amount, ct), "captured", "A capture");
        Status(
            await target.Channel.CaptureAsync(reference, capture, amount - 1, ct),
            HttpStatusCode.Conflict,
            "A capture under a key used for another amount");

        Guid refund = Guid.CreateVersion7();
        Refunded(await target.Channel.RefundAsync(reference, refund, amount, ct), "A refund");
        Status(
            await target.Channel.RefundAsync(reference, refund, amount - 1, ct),
            HttpStatusCode.Conflict,
            "A refund under a key used for another amount");
    }

    private static async Task UnknownKeyAsync(Target target, CancellationToken ct)
    {
        if (!await OffersAsync(target, "readByKey", ct))
            return;

        // Not a key's usual shape, so it cannot be one the channel was ever sent.
        string key = $"conformance-unknown-{Guid.NewGuid():N}-none";

        Status(await target.Channel.FindAsync(key, ct), HttpStatusCode.NotFound, "A read by a start key never used");
    }

    private static async Task FindByKeyAsync(Target target, CancellationToken ct)
    {
        if (!await OffersAsync(target, "readByKey", ct)
            || target.Excused(Profile.FindByKey)
            || target.Amount(Profile.Authorised) is not { } amount)
        {
            return;
        }

        Start start = Start.Of(amount);
        string reference = Opened(await target.Channel.StartAsync(start, ct), "authorised");

        string found = View(await target.Channel.FindAsync(start.Key, ct), reference, target.Profile.Currency);
        Expect(found == "authorised", $"A read by the key of a payment just authorised answered {found}.");
    }

    // A payment whose money is taken: authorised and captured, or taken at once by a one-step channel.
    private static async Task<string> CapturedAsync(Target target, long amount, CancellationToken ct)
    {
        Start start = Start.Of(amount);
        Answer answer = await target.Channel.StartAsync(start, ct);
        if (answer.Text("status") == "captured")
            return Opened(answer, "captured");

        string reference = Opened(answer, "authorised");
        string capture = $"capture:{start.OrderId}";
        Done(await target.Channel.CaptureAsync(reference, capture, amount, ct), "captured", "A capture");

        return reference;
    }

    // The two answers a refund that was not declined may have, status and body agreeing.
    private static string Refunded(Answer answer, string act)
    {
        string? status = answer.Text("status");
        Expect(
            (answer.Status, status) is (HttpStatusCode.Created, "succeeded") or (HttpStatusCode.Accepted, "accepted"),
            $"{act} answered {(int)answer.Status} with status {status}, neither 201 succeeded nor 202 accepted.");

        return status!;
    }

    // A capability the channel does not offer is one Payments never asks it for, so nor does the suite.
    private static async Task<bool> OffersAsync(Target target, string capability, CancellationToken ct) =>
        Stated(await target.Channel.CapabilitiesAsync(ct), capability) ?? false;

    private static bool? Stated(Answer answer, string capability) =>
        answer.Body is { } body && body.TryGetProperty(capability, out JsonElement value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            }
            : null;
}
