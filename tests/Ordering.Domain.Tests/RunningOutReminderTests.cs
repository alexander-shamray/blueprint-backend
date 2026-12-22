using Common.Domain;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Ordering.Domain.RegularPurchases.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>Which purchases a customer is reminded of, once each, and when they are next due one (ADR-364).</summary>
public class RunningOutReminderTests
{
    private static readonly DateTimeOffset Bought = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Ahead = TimeSpan.FromDays(3);

    private readonly CustomerId _customer = new(Guid.CreateVersion7());

    private readonly ProductId _milk = ProductId.New();

    private readonly ProductId _bread = ProductId.New();

    [Fact]
    public void It_is_due_when_the_first_product_starts_to_run_out()
    {
        Following(Of(_bread, lasts: 20), Of(_milk, lasts: 10)).DueAt.ShouldBe(Bought.AddDays(7));
    }

    [Fact]
    public void Several_products_are_one_reminder_that_names_the_customer_and_no_product()
    {
        RegularPurchase[] profile = [Of(_milk, lasts: 10), Of(_bread, lasts: 11)];
        RunningOutReminder reminder = Following(profile);
        Guid request = Guid.CreateVersion7();

        reminder.Remind(profile, Ahead, [request], Bought.AddDays(8));

        RegularPurchasesRunningOutDomainEvent raised = Raised(reminder).ShouldHaveSingleItem();
        raised.CustomerId.ShouldBe(_customer);
        raised.ReminderId.ShouldNotBe(Guid.Empty);
        raised.ErasedUnder.ShouldBe([request]);
        raised.OccurredAt.ShouldBe(Bought.AddDays(8));
        reminder.DueAt.ShouldBeNull();
    }

    [Fact]
    public void A_purchase_is_reminded_of_once_and_the_next_one_again()
    {
        RegularPurchase first = Of(_milk, lasts: 10);
        RunningOutReminder reminder = Following(first);
        reminder.Remind([first], Ahead, [], Bought.AddDays(8));

        reminder.Follow([first], Ahead);
        reminder.DueAt.ShouldBeNull("a derivation that finds the same purchase owes nothing");
        reminder.Remind([first], Ahead, [], Bought.AddDays(9));
        Raised(reminder).Count.ShouldBe(1);

        RegularPurchase next = Of(_milk, lasts: 10, boughtAt: Bought.AddDays(9));
        reminder.Follow([next], Ahead);
        reminder.DueAt.ShouldBe(Bought.AddDays(16));
        reminder.Remind([next], Ahead, [], Bought.AddDays(16));
        Raised(reminder).Count.ShouldBe(2);
        reminder.Reminded.ShouldBe([new RemindedPurchase(_milk, Bought.AddDays(9))]);
    }

    [Fact]
    public void A_product_that_starts_to_run_out_later_is_a_reminder_of_its_own()
    {
        RegularPurchase[] profile = [Of(_milk, lasts: 10), Of(_bread, lasts: 20)];
        RunningOutReminder reminder = Following(profile);

        reminder.Remind(profile, Ahead, [], Bought.AddDays(8));

        Raised(reminder).Count.ShouldBe(1);
        reminder.DueAt.ShouldBe(Bought.AddDays(17));
    }

    [Fact]
    public void A_cancelled_order_that_takes_the_last_purchase_back_owes_no_second_reminder()
    {
        RegularPurchase last = Of(_milk, lasts: 10, boughtAt: Bought.AddDays(9));
        RunningOutReminder reminder = Following(last);
        reminder.Remind([last], Ahead, [], Bought.AddDays(17));

        reminder.Follow([Of(_milk, lasts: 10)], Ahead);

        reminder.DueAt.ShouldBeNull();
    }

    [Fact]
    public void What_has_lapsed_is_passed_over_in_silence_and_not_looked_at_again()
    {
        RegularPurchase milk = Of(_milk, lasts: 10);
        RunningOutReminder reminder = Following(milk);

        reminder.Remind([milk], Ahead, [], Bought.AddDays(21));

        milk.SupplyAt(Bought.AddDays(21), Ahead).ShouldBe(Supply.Lapsed);
        Raised(reminder).ShouldBeEmpty();
        reminder.DueAt.ShouldBeNull();
    }

    [Fact]
    public void Nothing_is_raised_before_it_is_due_and_the_date_is_worked_out_again()
    {
        RunningOutReminder reminder = Following(Of(_milk, lasts: 10));
        RegularPurchase larger = Of(_milk, lasts: 30);

        reminder.Remind([larger], Ahead, [], Bought.AddDays(8));

        Raised(reminder).ShouldBeEmpty();
        reminder.DueAt.ShouldBe(Bought.AddDays(27));
    }

    [Fact]
    public void A_product_that_leaves_the_profile_is_forgotten_and_the_row_ages_from_the_latest_purchase()
    {
        RegularPurchase[] profile = [Of(_milk, lasts: 10), Of(_bread, lasts: 10, boughtAt: Bought.AddDays(-5))];
        RunningOutReminder reminder = Following(profile);
        reminder.Remind(profile, Ahead, [], Bought.AddDays(8));
        reminder.Reminded.Count.ShouldBe(2);
        reminder.LastBoughtAt.ShouldBe(Bought);

        reminder.Follow([profile[1]], Ahead);

        reminder.Reminded.ShouldBe([new RemindedPurchase(_bread, Bought.AddDays(-5))]);
        reminder.LastBoughtAt.ShouldBe(Bought.AddDays(-5));
    }

    [Fact]
    public void An_empty_profile_has_no_reminder()
    {
        Should.Throw<DomainException>(() => RunningOutReminder.For(_customer).Follow([], Ahead));
    }

    private RunningOutReminder Following(params RegularPurchase[] profile)
    {
        RunningOutReminder reminder = RunningOutReminder.For(_customer);
        reminder.Follow(profile, Ahead);

        return reminder;
    }

    private static IReadOnlyList<RegularPurchasesRunningOutDomainEvent> Raised(RunningOutReminder reminder) =>
        [.. reminder.DomainEvents.Cast<RegularPurchasesRunningOutDomainEvent>()];

    /// <summary>Bought three times ten days apart, the last lasting as many days as given.</summary>
    private static RegularPurchase Of(ProductId product, int lasts, DateTimeOffset? boughtAt = null)
    {
        DateTimeOffset last = boughtAt ?? Bought;

        return new RegularPurchase(product, 3, last.AddDays(-20), last, 1m, last.AddDays(lasts));
    }
}
