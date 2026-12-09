using System.Net;
using static Notifications.Conformance.Tests.Reading;

namespace Notifications.Conformance.Tests;

/// <summary>One rule of the protocol, named as a run reports it.</summary>
public sealed record ProtocolCheck(string Name, Func<Target, CancellationToken, Task> RunAsync);

/// <summary>
/// The neutral SMS provider protocol, version 1, as a provider must serve it (ADR-270): each check is a rule of
/// <c>docs/protocols/sms-provider-v1.yaml</c>, and none is the simulator's habit.
/// </summary>
public static class ProtocolChecks
{
    /// <summary>Every check, the list the suite runs on a provider and its own tests run on a reference.</summary>
    public static readonly IReadOnlyList<ProtocolCheck> All =
    [
        new("a message to a number in service answers 202 accepted, whatever script its text is in", AcceptedAsync),
        new("a message to a number the provider will never send to answers 422 refused", RefusedAsync),
        new("a message without the provider's key is refused, and is accepted once sent with it", RefusesKeyAsync),
        new("a repeat of an accepted message is answered accepted, whatever its body", AcceptedRepeatedAsync),
        new("a repeat of a refused message is answered refused, whatever its body", RefusedRepeatedAsync),
        new("a read of an accepted message answers 200 with a status, or 404 or 405", ReadAcceptedAsync),
        new("a read of an id never sent answers 404, or 405", ReadUnknownAsync),
        new("a read without the provider's key is refused", ReadRefusesKeyAsync)
    ];

    private static async Task AcceptedAsync(Target target, CancellationToken ct)
    {
        if (target.Number(Profile.Accepted) is not { } number)
            return;

        Accepted(await target.Provider.SendAsync(Message.Of(number), ct), "A message");
    }

    private static async Task RefusedAsync(Target target, CancellationToken ct)
    {
        if (target.Number(Profile.Refused) is not { } number)
            return;

        Refused(await target.Provider.SendAsync(Message.Of(number), ct), "A message to a number never sent to");
    }

    private static async Task RefusesKeyAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.RefusesKey) || target.Number(Profile.Accepted) is not { } number)
            return;

        Message message = Message.Of(number);
        KeyRefused(await target.Provider.SendWithKeyAsync(message, null, ct), "A message with no key");
        KeyRefused(
            await target.Provider.SendWithKeyAsync(message, $"unknown-{Guid.NewGuid():N}", ct),
            "A message with a key never issued");

        // A 401 is neither the first accepted nor the first refused request, so the id is still the caller's to use.
        Accepted(await target.Provider.SendAsync(message, ct), "A message refused for its key and sent again with it");

        KeyRefused(
            await target.Provider.SendWithKeyAsync(message, null, ct),
            "A message accepted and repeated with no key");
    }

    private static async Task AcceptedRepeatedAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.RemembersId) || target.Number(Profile.Accepted) is not { } number)
            return;

        Message message = Message.Of(number);
        Accepted(await target.Provider.SendAsync(message, ct), "A message");

        // A body the provider would refuse, where the profile has a number for one, else only another text.
        string other = target.Number(Profile.Refused) ?? number;
        Accepted(
            await target.Provider.SendAsync(message with { To = other, Text = "Another text" }, ct),
            "An accepted message repeated with another body");
    }

    private static async Task RefusedRepeatedAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.RemembersId) ||
            target.Number(Profile.Refused) is not { } number ||
            target.Number(Profile.Accepted) is not { } other)
        {
            return;
        }

        Message message = Message.Of(number);
        Refused(await target.Provider.SendAsync(message, ct), "A message to a number never sent to");
        Refused(
            await target.Provider.SendAsync(message with { To = other, Text = "Another text" }, ct),
            "A refused message repeated with another body");
    }

    private static async Task ReadAcceptedAsync(Target target, CancellationToken ct)
    {
        if (target.Number(Profile.Accepted) is not { } number)
            return;

        Message message = Message.Of(number);
        Accepted(await target.Provider.SendAsync(message, ct), "A message");

        // A provider may hold no status yet, a 404, or serve no read, a 405: either is no final word (ADR-294).
        Answer read = await target.Provider.ReadAsync(message.Id, ct);
        if (read.Status is not (HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed))
            Read(read, "A read of an accepted message");
    }

    private static async Task ReadUnknownAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.KnowsItsMessages))
            return;

        NotHeld(await target.Provider.ReadAsync(Guid.CreateVersion7(), ct), "A read of an id never sent");
    }

    private static async Task ReadRefusesKeyAsync(Target target, CancellationToken ct)
    {
        if (target.Excused(Profile.RefusesKey) || target.Number(Profile.Accepted) is not { } number)
            return;

        // The id is one the provider holds, so a 404 is not what is refused for.
        Message message = Message.Of(number);
        Accepted(await target.Provider.SendAsync(message, ct), "A message");

        KeyRefused(await target.Provider.ReadWithKeyAsync(message.Id, null, ct), "A read with no key");
        KeyRefused(
            await target.Provider.ReadWithKeyAsync(message.Id, $"unknown-{Guid.NewGuid():N}", ct),
            "A read with a key never issued");
    }
}
