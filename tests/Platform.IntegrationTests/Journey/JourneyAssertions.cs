using Notifications.Application.Rendering;
using Notifications.TestSupport;
using Shouldly;

namespace Platform.IntegrationTests.Journey;

/// <summary>What a scenario asserts about an order's end, shared by the journeys that end one (§12.1).</summary>
internal static class JourneyAssertions
{
    /// <summary>No consumer gave up on a message: a transition the saga declares is not one that faults.</summary>
    public static async Task AssertNothingDeadLetteredAsync(this JourneyWorld world) =>
        (await world.DeadLettersAsync()).ShouldBeEmpty("a scenario meant to fail nothing dead-lettered a message");

    public static bool Cancelled(OrderSnapshot s) => s is { OrderStatus: "Cancelled", SagaState: OrderSnapshot.None };

    /// <summary>The reviews raised for the order, exactly these: the saga sends each as a command as it
    /// finishes.</summary>
    public static Task ReviewsRaisedAsync(this JourneyWorld world, JourneyOrder order, params string[] reasons)
    {
        string[] wanted = [.. reasons.Order(StringComparer.Ordinal)];

        return Convergence.UntilAsync(
            async () => (await world.ReviewsAsync(order)).Order(StringComparer.Ordinal).SequenceEqual(wanted),
            Deadlines.Legs(2),
            $"the reviews {string.Join(", ", wanted)} raised, and no others");
    }

    /// <summary>Payments voids the authorisation off OrderCancelled itself, after the saga may have finished.</summary>
    public static Task RefundedAsync(this JourneyWorld world, JourneyOrder order) =>
        Convergence.UntilAsync(
            async () => await world.RefundsAsync(order) == 1,
            Deadlines.Legs(2),
            "the authorisation voided once");

    public static string Sent(string key) => $"{key}:Sent";

    /// <summary>A decline withheld from a customer who cancelled or let the payment lapse (ADR-049, ADR-244).</summary>
    public static string Suppressed(string key) => $"{key}:Suppressed";

    /// <summary>Exactly these notices in exactly these states: the ones the order owes and no others.</summary>
    public static async Task AssertNoticesAsync(this JourneyWorld world, JourneyOrder order, params string[] expected)
    {
        string[] wanted = [.. expected.Order(StringComparer.Ordinal)];
        string[] seen = [];

        try
        {
            await Convergence.UntilAsync(
                async () =>
                {
                    seen = [.. (await world.NoticesAsync(order)).Order(StringComparer.Ordinal)];

                    return seen.SequenceEqual(wanted);
                },
                Deadlines.Notified,
                $"the notices {string.Join(", ", wanted)}, and no others");
        }
        catch (TimeoutException lapsed)
        {
            throw new TimeoutException($"{lapsed.Message} It held {string.Join(", ", seen)}.", lapsed);
        }
    }

    /// <summary>The cancellation notice says why, in the customer's language and the saga's own vocabulary.</summary>
    public static async Task AssertToldWhyAsync(this JourneyWorld world, JourneyOrder order, string reason)
    {
        TemplateSet templates = TemplateSet.Embedded;
        int version = templates.CurrentVersion(TemplateKeys.OrderCancelled);
        string locale = world.Jurisdiction.Locale;
        Template cancelled = templates.Find(TemplateKeys.OrderCancelled, version, locale)!;

        MailpitMessage notice = (await world.MailAsync(order)).Single(m => m.Subject == cancelled.Subject);

        notice.Text.ShouldContain(
            templates.Reasons(version, locale)![reason],
            Case.Sensitive,
            $"the notice says why in {locale}: {reason}");
    }
}
