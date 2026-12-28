using Common.Contracts.Ordering.V1;
using Notifications.Application.Contacts;
using Notifications.Application.Delivery;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

/// <summary>The send worker's decisions, one row per case (ADR-049, ADR-052).</summary>
public class SendRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);

    private static OrderRecord Placed() => OrderRecord.For(Guid.CreateVersion7(), Guid.CreateVersion7(), Now);

    private static OrderRecord Cancelled(string? reason, string? origin)
    {
        OrderRecord record = Placed();
        record.Cancel(reason, origin, Now).ShouldBeTrue();
        return record;
    }

    public static TheoryData<string> EveryKeyButTheDecline() =>
        [.. TemplateKeys.Placeholders.Keys.Where(k => k != TemplateKeys.PaymentDeclined)];

    /// <summary>ADR-049's reading: the workflow's origin, and no other, is not the customer's.</summary>
    public static TheoryData<string?, string?, bool> Readings() => new()
    {
        // The workflow's, whatever the reason.
        { CancelReasons.PaymentDeclined, CancelOrigins.Workflow, false },
        { CancelReasons.PaymentTimeout, CancelOrigins.Workflow, false },
        { CancelReasons.OutOfStock, CancelOrigins.Workflow, false },

        // The customer's, whatever the reason: a caller may assert a payment one (§9.6).
        { CancelReasons.CustomerRequest, CancelOrigins.User, true },
        { CancelReasons.PaymentDeclined, CancelOrigins.User, true },

        // Absent, as an older publisher sends it, or a third a newer one could send: the reason is never read.
        { CancelReasons.PaymentDeclined, null, true },
        { CancelReasons.PaymentTimeout, null, true },
        { CancelReasons.OutOfStock, null, true },
        { CancelReasons.CustomerRequest, null, true },
        { null, null, true },
        { CancelReasons.PaymentDeclined, "system", true },
        { CancelReasons.CustomerRequest, "system", true },
    };

    /// <summary>ADR-244's reading, with ADR-417's prices: the workflow's origin first, and only then its reason.</summary>
    public static TheoryData<string?, string?, bool> UnpaidEnds() => new()
    {
        { CancelReasons.PaymentTimeout, CancelOrigins.Workflow, true },
        { CancelReasons.PriceDeclined, CancelOrigins.Workflow, true },
        { CancelReasons.PriceUnanswered, CancelOrigins.Workflow, true },

        // The workflow's for anything else sends the decline, as ADR-049 did.
        { CancelReasons.PaymentDeclined, CancelOrigins.Workflow, false },
        { CancelReasons.OutOfStock, CancelOrigins.Workflow, false },
        { CancelReasons.StockTimeout, CancelOrigins.Workflow, false },
        { null, CancelOrigins.Workflow, false },

        // A timeout nobody but the workflow states as a fact; these suppress as the customer's instead.
        { CancelReasons.PaymentTimeout, CancelOrigins.User, false },
        { CancelReasons.PaymentTimeout, null, false },
        { CancelReasons.PaymentTimeout, "system", false },
        { CancelReasons.PriceUnanswered, null, false },
    };

    /// <summary>A stored contact's age in minutes: ADR-052's fifteen fresh, a day served stale.</summary>
    public static TheoryData<int, ContactAge> Ages() => new()
    {
        { 0, ContactAge.Fresh },
        { 14, ContactAge.Fresh },
        { 15, ContactAge.Stale },
        { 60, ContactAge.Stale },
        { (24 * 60) - 1, ContactAge.Stale },
        { 24 * 60, ContactAge.Expired },
        { 3 * 24 * 60, ContactAge.Expired },
    };

    [Theory]
    [MemberData(nameof(EveryKeyButTheDecline))]
    public void A_notice_waits_for_its_order_record_and_for_nothing_more(string key)
    {
        SendRules.AwaitsOrderRecord(key, null).ShouldBeTrue("§9.4 orders nothing between the events");
        SendRules.AwaitsOrderRecord(key, Placed()).ShouldBeFalse();
    }

    [Fact]
    public void A_decline_waits_for_its_order_record_and_then_for_its_cancellation()
    {
        SendRules.AwaitsOrderRecord(TemplateKeys.PaymentDeclined, null).ShouldBeTrue();
        SendRules
            .AwaitsOrderRecord(TemplateKeys.PaymentDeclined, Placed())
            .ShouldBeTrue("every decline has a cancellation, published before or after it (§9.6)");
        SendRules
            .AwaitsOrderRecord(
                TemplateKeys.PaymentDeclined,
                Cancelled(CancelReasons.PaymentDeclined, CancelOrigins.Workflow))
            .ShouldBeFalse();
    }

    [Theory]
    [MemberData(nameof(Readings))]
    public void A_cancellation_is_the_customer_s_exactly_when_its_origin_is_not_the_workflow_s(
        string? reason,
        string? origin,
        bool customers)
    {
        SendRules.CustomerCancelled(Cancelled(reason, origin)).ShouldBe(customers);
    }

    [Theory]
    [MemberData(nameof(UnpaidEnds))]
    public void A_decline_is_suppressed_exactly_when_the_customer_cancelled_or_no_bank_ended_the_order(
        string? reason,
        string? origin,
        bool unpaid)
    {
        OrderRecord record = Cancelled(reason, origin);

        SendRules.EndedUnpaid(record).ShouldBe(unpaid);
        SendRules
            .Suppresses(TemplateKeys.PaymentDeclined, record)
            .ShouldBe(unpaid || SendRules.CustomerCancelled(record));
    }

    [Theory]
    [MemberData(nameof(EveryKeyButTheDecline))]
    public void Nothing_but_a_decline_is_ever_suppressed(string key)
    {
        SendRules
            .Suppresses(key, Cancelled(CancelReasons.CustomerRequest, CancelOrigins.User))
            .ShouldBeFalse("the cancellation itself, and every other notice, goes to the customer who cancelled");
    }

    [Fact]
    public void An_order_nobody_cancelled_was_not_cancelled_by_the_customer_nor_ended_unpaid()
    {
        SendRules.CustomerCancelled(Placed()).ShouldBeFalse();
        SendRules.EndedUnpaid(Placed()).ShouldBeFalse();
    }

    [Theory]
    [MemberData(nameof(Ages))]
    public void A_stored_contact_s_age_is_read_against_both_numbers(int minutes, ContactAge expected)
    {
        ContactRecord stored = new("aigerim@example.test", "kk", null, Now.AddMinutes(-minutes));

        SendRules.AgeOf(stored, Now, new ContactOptions()).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, 5, ContactAge.Stale)]
    [InlineData(null, 24 * 60, ContactAge.Expired)]
    [InlineData(ContactLimits.NoNumber, 5, ContactAge.Fresh)]
    [InlineData("+99900000001", 5, ContactAge.Fresh)]
    public void A_row_that_never_asked_for_a_number_is_not_fresh_where_one_is_needed(
        string? number,
        int minutes,
        ContactAge expected)
    {
        ContactRecord stored = new("aigerim@example.test", "kk", number, Now.AddMinutes(-minutes));

        SendRules.AgeOf(stored, Now, new ContactOptions(), needsNumber: true).ShouldBe(expected);
    }

    [Fact]
    public void No_stored_contact_is_absent()
    {
        SendRules.AgeOf(null, Now, new ContactOptions()).ShouldBe(ContactAge.Absent);
    }

    [Fact]
    public void A_contact_fetched_ahead_of_this_host_s_clock_is_fresh()
    {
        // The stored instant is the clock of whichever replica wrote it.
        ContactRecord stored = new("aigerim@example.test", null, null, Now.AddSeconds(5));

        SendRules.AgeOf(stored, Now, new ContactOptions()).ShouldBe(ContactAge.Fresh);
    }

    [Fact]
    public void A_price_proposal_expires_at_the_instant_its_answer_is_due_and_no_other_notice_does()
    {
        string stored = ParametersFormat.Write(
            new NotificationParameters { OrderId = Guid.CreateVersion7(), OccurredAt = Now, AnswerBy = Now });

        DateTimeOffset? due = SendRules.AnswerBy(TemplateKeys.OrderPriceProposed, stored);

        due.ShouldBe(Now);
        SendRules.HasExpired(due, Now - TimeSpan.FromTicks(1)).ShouldBeFalse();
        SendRules.HasExpired(due, Now).ShouldBeTrue();
        SendRules.AnswerBy(TemplateKeys.OrderPlaced, "not read").ShouldBeNull("its send reads them, and may back off");
        SendRules.AnswerBy(TemplateKeys.OrderPriceProposed, "").ShouldBeNull("an erasure empties an accepted text's");
        SendRules.HasExpired(null, Now).ShouldBeFalse();
    }

    [Fact]
    public void A_provider_drops_an_undelivered_notice_at_the_earlier_of_its_age_and_its_answer()
    {
        TimeSpan age = TimeSpan.FromDays(1);

        SendRules.GiveUpAt(Now, age, null).ShouldBe(Now + age);
        SendRules.GiveUpAt(Now, age, Now.AddMinutes(5)).ShouldBe(Now.AddMinutes(5));
        SendRules.GiveUpAt(Now, age, Now.AddDays(2)).ShouldBe(Now + age);
    }

    [Fact]
    public void The_give_up_age_is_reached_at_its_instant_and_not_before()
    {
        TimeSpan age = TimeSpan.FromDays(1);

        SendRules.HasGivenUp(Now, Now + age - TimeSpan.FromTicks(1), age).ShouldBeFalse();
        SendRules.HasGivenUp(Now, Now + age, age).ShouldBeTrue();
    }
}
