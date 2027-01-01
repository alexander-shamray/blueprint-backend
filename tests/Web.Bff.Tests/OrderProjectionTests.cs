// Removed with: Ordering
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Web.Bff.Messaging;
using Web.Bff.Orders;
using Web.Bff.Persistence;
using Web.Bff.Privacy;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-051's handlers against the real schema, driven through the host's own registrations.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderProjectionTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _customer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_placement_into_an_empty_table_creates_the_owned_row_with_its_lines()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CustomerId.ShouldBe(_customer);
        row.Currency.ShouldBe(OrderEvents.Currency);
        row.TotalAmount.ShouldBe(OrderEvents.Total);
        row.AuthorisationAmount.ShouldBe(OrderEvents.AuthorisationAmount);
        row.PlacedAt.ShouldBe(At);
        row.AsOf.ShouldBe(row.FirstSeenAt, "one write, one instant from the BFF's clock");

        ProjectedLine line = (await fixture.LinesAsync(order)).ShouldHaveSingleItem();
        line.ShouldBe(new ProjectedLine
        {
            LineNumber = 1,
            LineId = OrderEvents.LampLine,
            ProductId = OrderEvents.Lamp,
            Unit = "C62",
            OrderedQuantity = 3,
            Quantity = 3,
            UnitPrice = 19.99m
        });
    }

    [Fact]
    public async Task A_fractional_line_is_stored_as_it_was_sent()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At, quantity: 1.25m));
        await ApplyAsync(OrderEvents.Confirmed(order, _customer, At, quantity: 1.25m));

        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().Quantity.ShouldBe(1.25m, "ADR-282's column");
    }

    [Fact]
    public async Task An_amendment_replaces_the_total_and_the_lines_and_keeps_its_revision()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));

        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(1), revision: 1, quantity: 2.5m));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.TotalAmount.ShouldBe(2.5m * 19.99m, "ADR-324: the total packed, not the total placed");
        row.Revision.ShouldBe(1);
        row.CustomerId.ShouldBe(_customer);
        row.AsOf.ShouldBeGreaterThan(row.FirstSeenAt);
        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().ShouldBe(new ProjectedLine
        {
            LineNumber = 1,
            LineId = OrderEvents.LampLine,
            ProductId = OrderEvents.Lamp,
            Unit = "C62",
            OrderedQuantity = 3,
            Quantity = 2.5m,
            UnitPrice = 19.99m
        });
        row.AuthorisationAmount.ShouldBe(OrderEvents.AuthorisationAmount, "fixed when the order was placed (ADR-315)");
    }

    [Fact]
    public async Task What_the_total_is_made_of_is_written_with_it_and_an_amendment_replaces_or_clears_it()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.PlacedInParts(order, _customer, At));
        await ApplyAsync(OrderEvents.Confirmed(order, _customer, At.AddMinutes(1)));

        StoredBreakdown parts =
            (await StoredAsync(order)).ShouldNotBeNull("the confirmation finds a total and moves neither");
        (parts.Subtotal, parts.Discount, parts.Charges, parts.Revision).ShouldBe((59.97m, 5m, 4.50m, null));
        ProjectedLine placed = (await fixture.LinesAsync(order)).ShouldHaveSingleItem();
        (placed.DiscountAmount, placed.TaxAmount, placed.TaxRate).ShouldBe((5m, 9.16m, 0.2m));

        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(1), revision: 1) with
        {
            SubtotalAmount = 39.98m,
            DiscountAmount = 0m,
            ChargesAmount = 0m,
            TaxAmount = 0m,
            PricesIncludeTax = false,
            Charges = []
        });
        StoredBreakdown amended = (await StoredAsync(order)).ShouldNotBeNull();
        (amended.Subtotal, amended.Revision).ShouldBe((39.98m, 1));

        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(2), revision: 2, quantity: 1));
        (await StoredAsync(order)).ShouldBeNull("a publisher that does not say leaves no parts of an older total");
        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().TaxAmount.ShouldBeNull();
    }

    [Fact]
    public async Task A_placement_an_amendment_outran_leaves_the_parts_as_it_leaves_the_total()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(1)));

        await ApplyAsync(OrderEvents.PlacedInParts(order, _customer, At));

        (await fixture.OrderAsync(order)).ShouldNotBeNull().TotalAmount.ShouldBe(39.98m);
        (await StoredAsync(order)).ShouldBeNull();
    }

    private async Task<StoredBreakdown?> StoredAsync(Guid order) =>
        (await fixture.OrderAsync(order)).ShouldNotBeNull().Breakdown is { } json
            ? JsonSerializer.Deserialize<StoredBreakdown>(json)
            : null;

    [Fact]
    public async Task A_packing_is_kept_as_its_instant_and_moves_neither_the_total_nor_the_lines()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));
        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(1), revision: 1, quantity: 2.5m));
        IReadOnlyList<ProjectedLine> lines = await fixture.LinesAsync(order);

        await ApplyAsync(OrderEvents.Packed(order, At.AddHours(2), revision: 1, quantity: 2.5m));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.PackedAt.ShouldBe(At.AddHours(2));
        row.TotalAmount.ShouldBe(2.5m * 19.99m);
        row.Revision.ShouldBe(1);
        (await fixture.LinesAsync(order)).ShouldBe(lines);
    }

    [Fact]
    public async Task A_unit_wider_than_its_column_is_dropped_and_the_line_kept()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At, unit: "KILO"));

        ProjectedLine line = (await fixture.LinesAsync(order)).ShouldHaveSingleItem();
        line.Unit.ShouldBeNull();
        line.Quantity.ShouldBe(3);
    }

    [Fact]
    public async Task A_revision_the_row_has_reached_or_passed_writes_nothing()
    {
        // Handled directly, as the inbox would skip a repeat; a stale revision is a different message it passes.
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));
        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(2), revision: 2, quantity: 1));
        ProjectedOrder second = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(1), revision: 1, quantity: 2));
        await ApplyAsync(OrderEvents.Amended(order, At.AddHours(3), revision: 2, quantity: 2));

        (await fixture.OrderAsync(order)).ShouldBe(second, "a revision not above the row's writes nothing");
        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().Quantity.ShouldBe(1);
    }

    [Fact]
    public async Task Each_refund_of_an_order_is_counted_once_and_the_order_reads_their_sum()
    {
        // ADR-258: PaymentRefunded comes once for each refund, with that refund's amount.
        Guid order = Guid.CreateVersion7();
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        PaymentRefunded later = OrderEvents.Refunded(order, At.AddHours(2), second, 5.25m);

        await ApplyAsync(later);
        await ApplyAsync(OrderEvents.Refunded(order, At.AddHours(1), first, 10m));

        ProjectedOrder twice = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        twice.RefundedAmount.ShouldBe(15.25m);
        twice.RefundedAt.ShouldBe(At.AddHours(1), "the first money back, in whichever order the two arrived");

        // Handled directly, as the inbox would skip a repeat before the handler.
        await ApplyAsync(later);
        await ApplyAsync(OrderEvents.Refunded(order, At.AddHours(3), first, 10m));

        (await fixture.OrderAsync(order)).ShouldBe(twice, "a refund already counted writes nothing, AsOf included");
        (await RefundRowsAsync(order)).ShouldBe(2);
    }

    [Fact]
    public async Task A_refund_the_version_before_wrote_on_the_order_is_kept_when_the_next_one_arrives()
    {
        // §7.4: a pod of the version before writes the order's columns alone, and its refund has no row.
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.Orders (OrderId, RefundedAt, RefundedAmount, PaymentCurrency, FirstSeenAt, AsOf)
            VALUES ({0}, {1}, 10.00, 'GBP', {1}, {1});
            """,
            order,
            At);

        await ApplyAsync(OrderEvents.Refunded(order, At.AddHours(1), Guid.CreateVersion7(), 5.25m));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.RefundedAmount.ShouldBe(15.25m, "the sum is taken over both, and never replaces what was there");
        row.RefundedAt.ShouldBe(At);
        (await RefundRowsAsync(order)).ShouldBe(2);
    }

    [Fact]
    public async Task A_refund_that_names_none_is_kept_under_its_order_as_the_one_refund_it_was()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Refunded(order, At));
        await ApplyAsync(OrderEvents.Refunded(order, At.AddHours(1)));

        (await fixture.OrderAsync(order)).ShouldNotBeNull().RefundedAmount.ShouldBe(OrderEvents.Total);
        (await fixture.ScalarAsync<Guid>("SELECT Value = RefundId FROM bff.OrderRefunds WHERE OrderId = {0}", order))
            .ShouldBe(order);
    }

    private Task<int> RefundRowsAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.OrderRefunds WHERE OrderId = {0}", order);

    [Fact]
    public async Task A_redelivered_placement_writes_nothing()
    {
        Guid order = Guid.CreateVersion7();
        OrderPlaced placed = OrderEvents.Placed(order, _customer, At);

        await ApplyAsync(placed);
        ProjectedOrder first = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        await ApplyAsync(placed);

        (await fixture.OrderAsync(order)).ShouldBe(first, "a set column is never written again, AsOf included");
        (await fixture.LinesAsync(order)).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("Confirmed")]
    [InlineData("Amended")]
    [InlineData("Packed")]
    [InlineData("PriceHoldExtended")]
    [InlineData("PriceProposed")]
    [InlineData("PriceProposalClosed")]
    [InlineData("Repriced")]
    [InlineData("Cancelled")]
    [InlineData("Authorised")]
    [InlineData("ActionRequired")]
    [InlineData("Captured")]
    [InlineData("Refunded")]
    [InlineData("Dispatched")]
    [InlineData("Delivered")]
    public async Task A_later_second_copy_of_any_other_event_writes_nothing(string name)
    {
        // Handled directly, as the inbox would skip a repeat before the handler; later, so only the guard holds it.
        Guid order = Guid.CreateVersion7();
        await EventAsync(name, order);
        ProjectedOrder first = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        // A later deadline is a new fact, so the same extension is what comes twice.
        await EventAsync(name, order, name == "PriceHoldExtended" ? default : TimeSpan.FromHours(1));

        (await fixture.OrderAsync(order)).ShouldBe(first, "a set column is never written again, AsOf included");
    }

    public static TheoryData<string, string> Pairs()
    {
        string[] ordering = ["Placed", "Confirmed", "Cancelled"];
        TheoryData<string, string> pairs = new()
        {
            { "Placed", "Confirmed" },
            { "Placed", "Cancelled" },
            { "Confirmed", "Cancelled" },
            { "Amended", "Packed" }
        };

        string[] others =
        [
            "Amended",
            "Packed",
            "Authorised",
            "ActionRequired",
            "Captured",
            "Refunded",
            "Dispatched",
            "Delivered",
            "ReceiptIssued"
        ];

        foreach (string other in others)
        {
            foreach (string attributing in ordering)
                pairs.Add(other, attributing);
        }

        // Apart from the rest, since a re-pricing meets each of these at another column.
        string[] prices = ["PriceHoldExtended", "PriceProposed", "PriceProposalClosed", "Repriced"];
        string[] met = ["PlacedInParts", "Confirmed", "Amended", "Cancelled", "ActionRequired", "Refunded"];

        for (int i = 0; i < prices.Length; i++)
        {
            foreach (string other in met.Concat(prices.Skip(i + 1)))
                pairs.Add(prices[i], other);
        }

        return pairs;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public async Task Every_pair_commutes(string first, string second)
    {
        // Two orders, one per arrival order; the facts must agree whichever event landed first (§9.4, §10.7).
        Guid forwards = Guid.CreateVersion7();
        Guid backwards = Guid.CreateVersion7();

        await EventAsync(first, forwards);
        await EventAsync(second, forwards);
        await EventAsync(second, backwards);
        await EventAsync(first, backwards);

        ProjectedOrder one = (await fixture.OrderAsync(forwards)).ShouldNotBeNull();
        ProjectedOrder other = (await fixture.OrderAsync(backwards)).ShouldNotBeNull();
        other.Facts().ShouldBe(one.Facts());
        (await fixture.LinesAsync(backwards)).ShouldBe(await fixture.LinesAsync(forwards));
        (await PriceProposalsAsync(backwards)).ShouldBe(await PriceProposalsAsync(forwards));
    }

    [Fact]
    public async Task Every_arrival_order_of_a_repriced_and_amended_order_gives_one_row()
    {
        // Three writers of the total, the lines and the most to be charged, which no pair puts together.
        string[] events = ["PlacedInParts", "Repriced", "Amended", "Confirmed"];
        Guid expected = Guid.CreateVersion7();
        foreach (string name in events)
            await EventAsync(name, expected);
        ProjectedOrder row = (await fixture.OrderAsync(expected)).ShouldNotBeNull();
        row.TotalAmount.ShouldBe(39.98m);
        row.AuthorisationAmount.ShouldBe(80m, "an amendment moves no authorisation (ADR-315), and a new price does");

        foreach (string[] order in Orders(events))
        {
            Guid id = Guid.CreateVersion7();
            foreach (string name in order)
                await EventAsync(name, id);

            string arrival = string.Join(", ", order);
            (await fixture.OrderAsync(id)).ShouldNotBeNull().Facts().ShouldBe(row.Facts(), arrival);
            (await fixture.LinesAsync(id)).ShouldBe(await fixture.LinesAsync(expected), arrival);
        }
    }

    [Fact]
    public async Task A_repriced_orders_charge_lines_are_its_placements_whichever_event_came_first()
    {
        foreach (string[] arrival in Orders(["PlacedInParts", "Repriced", "Confirmed"]))
        {
            Guid order = Guid.CreateVersion7();
            foreach (string name in arrival)
            {
                await (name == "Confirmed"
                    ? ApplyAsync(OrderEvents.Confirmed(order, _customer, At.AddMinutes(3)) with
                    {
                        TotalAmount = 73.47m,
                        SubtotalAmount = 74.97m,
                        DiscountAmount = 6m,
                        ChargesAmount = 4.50m,
                        TaxAmount = 12.25m,
                        PricesIncludeTax = true,
                        Charges = [new ConfirmedCharge("delivery at the new price", 4.50m, 0m, "standard", 0.2m, 0.75m)]
                    })
                    : EventAsync(name, order));
            }

            string came = string.Join(", ", arrival);
            StoredBreakdown stored = (await StoredAsync(order)).ShouldNotBeNull(came);
            stored.Subtotal.ShouldBe(59.97m, came);
            stored.ChargeLines.ShouldHaveSingleItem().Kind.ShouldBe("delivery", came);
            BreakdownFacts shown = (await DetailAsync(order)).Breakdown.ShouldNotBeNull(came);
            shown.Subtotal.Amount.ShouldBe(74.97m, came);
        }
    }

    private static IEnumerable<string[]> Orders(string[] names) =>
        names.Length == 1
            ? [names]
            : names.SelectMany(first =>
                Orders([.. names.Where(name => name != first)]).Select(rest => (string[])[first, .. rest]));

    private Task<string> PriceProposalsAsync(Guid order) =>
        fixture.ScalarAsync<string>(
            """
            SELECT Value = COALESCE(STRING_AGG(CONCAT_WS('|', ProposalId, Attempt, Currency, HeldTotalAmount,
                TotalAmount, HeldAuthorisationAmount, AuthorisationAmount, Lines, ProposedAt, ExpiresAt, ClosedAt,
                Outcome), ';'), '')
            FROM bff.OrderPriceProposals
            WHERE OrderId = {0}
            """,
            order);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_repricing_replaces_the_totals_the_breakdown_and_the_line_prices(bool placedFirst)
    {
        Guid order = Guid.CreateVersion7();
        await EventAsync(placedFirst ? "PlacedInParts" : "Repriced", order);
        DateTimeOffset before = (await fixture.OrderAsync(order)).ShouldNotBeNull().AsOf;

        await EventAsync(placedFirst ? "Repriced" : "PlacedInParts", order);

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.AsOf.ShouldBeGreaterThan(before);
        row.Revision.ShouldBeNull("a re-pricing is no amendment");
        ProjectedLine line = (await fixture.LinesAsync(order)).ShouldHaveSingleItem();
        (line.UnitPrice, line.DiscountAmount, line.TaxAmount).ShouldBe((24.99m, 6m, 11.50m));
        (line.Quantity, line.TaxRate).ShouldBe((3m, 0.2m), "the event says neither, so the placement's stand");

        OrderDetail detail = await DetailAsync(order);
        detail.Total.ShouldBe(Gbp(73.47m));
        detail.AuthorisationAmount.ShouldBe(Gbp(80m));
        BreakdownFacts parts = detail.Breakdown.ShouldNotBeNull();
        (parts.Subtotal, parts.Discount, parts.ChargesTotal, parts.Tax)
            .ShouldBe((Gbp(74.97m), Gbp(6m), Gbp(4.50m), Gbp(12.25m)));
        parts.PricesIncludeTax.ShouldBeTrue();
        parts.Charges.ShouldHaveSingleItem().Amount.ShouldBe(Gbp(4.50m));
    }

    [Fact]
    public async Task A_repricing_before_its_placement_is_applied_when_the_lines_arrive()
    {
        Guid order = Guid.CreateVersion7();
        await EventAsync("Repriced", order);
        (await fixture.LinesAsync(order)).ShouldBeEmpty("the event names no quantity, so it has no line to write");

        await EventAsync("Confirmed", order);

        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().UnitPrice.ShouldBe(24.99m);
        (await fixture.OrderAsync(order)).ShouldNotBeNull().TotalAmount.ShouldBe(73.47m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_amendment_wins_over_a_repricing_whichever_comes_first(bool amendedFirst)
    {
        Guid order = Guid.CreateVersion7();
        await EventAsync("PlacedInParts", order);

        await EventAsync(amendedFirst ? "Amended" : "Repriced", order);
        await EventAsync(amendedFirst ? "Repriced" : "Amended", order);

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        (row.TotalAmount, row.Revision).ShouldBe((39.98m, 1));
        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().UnitPrice.ShouldBe(19.99m);
        (await DetailAsync(order)).Breakdown.ShouldBeNull("the amendment's publisher did not say");
    }

    [Fact]
    public async Task A_lower_attempt_changes_nothing()
    {
        Guid order = Guid.CreateVersion7();
        await EventAsync("PlacedInParts", order);
        await ApplyAsync(OrderEvents.Repriced(order, At.AddMinutes(9), attempt: 3));
        ProjectedOrder third = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        await ApplyAsync(OrderEvents.Repriced(order, At.AddMinutes(5)) with
        {
            TotalAmount = 1m,
            Lines = [new RepricedLine(OrderEvents.LampLine, OrderEvents.Lamp, 1m, 0m, 0m)]
        });

        (await fixture.OrderAsync(order)).ShouldBe(third);
        (await fixture.LinesAsync(order)).ShouldHaveSingleItem().UnitPrice.ShouldBe(24.99m);
    }

    [Fact]
    public async Task The_later_deadline_stands()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.PriceHoldExtended(order, At, At.AddMinutes(40)));
        await ApplyAsync(OrderEvents.PriceHoldExtended(order, At, At.AddMinutes(20)));
        await ApplyAsync(OrderEvents.Placed(order, _customer, At) with { PriceHeldUntil = At.AddMinutes(10) });
        (await fixture.OrderAsync(order)).ShouldNotBeNull().PriceHeldUntil.ShouldBe(At.AddMinutes(40));

        await ApplyAsync(OrderEvents.Repriced(order, At.AddMinutes(30)));
        (await fixture.OrderAsync(order)).ShouldNotBeNull().PriceHeldUntil.ShouldBe(At.AddMinutes(60));

        Guid unheld = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.PriceHoldExtended(unheld, At, At.AddMinutes(40)));
        await ApplyAsync(OrderEvents.Placed(unheld, _customer, At));
        (await fixture.OrderAsync(unheld)).ShouldNotBeNull().PriceHeldUntil.ShouldBe(
            At.AddMinutes(40),
            "a placement that says no deadline takes none away");
    }

    [Fact]
    public async Task A_refund_of_an_ended_attempt_is_not_the_orders()
    {
        Guid order = Guid.CreateVersion7();
        await EventAsync("PlacedInParts", order);
        ProjectedOrder placed = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        await ApplyAsync(OrderEvents.Refunded(order, At, Guid.CreateVersion7()) with { EndedAttempt = 1 });

        (await fixture.OrderAsync(order)).ShouldBe(placed, "the buyer still owes the attempt that is live");
        (await RefundRowsAsync(order)).ShouldBe(0);
    }

    [Fact]
    public async Task The_action_of_the_newest_attempt_stands_and_a_repricing_clears_an_older_ones()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.ActionRequired(order, At));
        await ApplyAsync(OrderEvents.Repriced(order, At.AddMinutes(1)));
        ProjectedOrder cleared = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        cleared.PaymentActionKind.ShouldBeNull("the link pays for a price the order no longer has");

        await ApplyAsync(OrderEvents.ActionRequired(order, At));
        (await fixture.OrderAsync(order)).ShouldBe(cleared, "a late copy brings no dead link back");

        await ApplyAsync(OrderEvents.ActionRequired(order, At.AddMinutes(2), "display") with { Attempt = 2 });
        ProjectedOrder second = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        (second.PaymentActionKind, second.PaymentActionAttempt).ShouldBe(("display", 2));
        second.AsOf.ShouldBeGreaterThan(cleared.AsOf);
    }

    [Fact]
    public async Task An_action_of_a_later_attempt_replaces_the_one_before_it_though_no_new_price_has_arrived()
    {
        Guid order = Guid.CreateVersion7();

        // As the version before writes one: with no attempt, since it knew only the first.
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.Orders (OrderId, PaymentActionKind, PaymentActionExpiresAt, FirstSeenAt, AsOf)
            VALUES ({0}, 'redirect', {1}, {1}, {1});
            """,
            order,
            At);

        await ApplyAsync(OrderEvents.ActionRequired(order, At.AddMinutes(2), "display") with { Attempt = 2 });
        await ApplyAsync(OrderEvents.ActionRequired(order, At.AddMinutes(3)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        (row.PaymentActionKind, row.PaymentActionAttempt).ShouldBe(("display", 2));
        row.PaymentActionExpiresAt.ShouldBe(At.AddMinutes(17));

        await ApplyAsync(OrderEvents.Repriced(order, At.AddMinutes(1)));
        (await fixture.OrderAsync(order)).ShouldNotBeNull().PaymentActionKind.ShouldBe("display", "it is that price's");
    }

    [Fact]
    public async Task A_repricing_whose_currency_cannot_be_stored_writes_nothing()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Repriced(order, At) with { Currency = "POUNDS" });
        await ApplyAsync(OrderEvents.PriceProposed(order, At) with { Currency = "POUNDS" });

        (await fixture.OrderAsync(order)).ShouldBeNull();
    }

    [Fact]
    public async Task An_outcome_wider_than_its_column_is_dropped_and_the_end_kept()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.PriceProposalClosed(order, At, new string('z', ProjectionLimits.PriceOutcomeMaxLength + 1)));

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM bff.OrderPriceProposals
            WHERE OrderId = {0} AND ClosedAt IS NOT NULL AND Outcome IS NULL
            """,
            order)).ShouldBe(1);
    }

    private async Task<OrderDetail> DetailAsync(Guid order) =>
        (await fixture.Factory.Services
            .GetRequiredService<OrderReader>()
            .FindAsync(_customer, order, locale: null, TestContext.Current.CancellationToken)).Value;

    private static Money Gbp(decimal amount) => new(amount, OrderEvents.Currency);

    [Fact]
    public async Task A_cancellation_first_keeps_its_member_when_the_placement_lands()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Cancelled(order, _customer, At, CancelReasons.OutOfStock, CancelOrigins.Workflow));
        ProjectedOrder cancelled = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        cancelled.TotalAmount.ShouldBeNull("OrderCancelled carries no total, which the read reports as null (E.6.10)");
        (await fixture.LinesAsync(order)).ShouldBeEmpty();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At.AddMinutes(-1)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CancelOutcome.ShouldBe(BuyerStatuses.OutOfStock);
        row.CancelledAt.ShouldBe(At);
        row.PlacedAt.ShouldBe(At.AddMinutes(-1));
        row.TotalAmount.ShouldBe(OrderEvents.Total);
        (await fixture.LinesAsync(order)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_payment_event_first_creates_an_unowned_row_the_placement_attributes()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Authorised(order, At));

        ProjectedOrder unowned = (await fixture.OrderAsync(order)).ShouldNotBeNull(
            "§10.7 inserts on a missing row rather than dropping the event");
        unowned.CustomerId.ShouldBeNull();
        unowned.AuthorisedAmount.ShouldBe(OrderEvents.Total);
        unowned.PaymentCurrency.ShouldBe(OrderEvents.Currency, "an amount is stored with the currency that labels it");
        unowned.Currency.ShouldBeNull("the order's own currency is Ordering's to write");

        await ApplyAsync(OrderEvents.Placed(order, _customer, At.AddMinutes(-1)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CustomerId.ShouldBe(_customer);
        row.FirstSeenAt.ShouldBe(unowned.FirstSeenAt, "the list's keyset column never moves (ADR-051)");
        row.AsOf.ShouldBeGreaterThan(unowned.AsOf, "a write that changes the row moves AsOf");
    }

    [Fact]
    public async Task A_disagreeing_customer_is_left_alone()
    {
        Guid order = Guid.CreateVersion7();
        Guid stranger = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At));
        await ApplyAsync(OrderEvents.Confirmed(order, stranger, At.AddMinutes(1)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CustomerId.ShouldBe(_customer, "moving an order between buyers shows it to the wrong one (§10.7)");
        row.ConfirmedAt.ShouldBe(At.AddMinutes(1), "the step itself still lands");
    }

    [Fact]
    public async Task A_disagreeing_customer_is_logged_and_an_agreeing_one_is_not()
    {
        // Built by hand for its logger: an inverted comparison would warn on every event and change no row.
        Guid order = Guid.CreateVersion7();
        WarningLog log = new();
        SqlConnectionFactory connections = new(fixture.ConnectionString);
        OrderProjection projection = new(connections, new SqlErasedSubjects(connections), TimeProvider.System, log);

        await projection.HandleAsync(OrderEvents.Placed(order, _customer, At), TestContext.Current.CancellationToken);
        await projection.HandleAsync(
            OrderEvents.Confirmed(order, _customer, At.AddMinutes(1)),
            TestContext.Current.CancellationToken);

        log.Warnings.ShouldBeEmpty("the customer agreed both times");

        OrderConfirmed stranger = OrderEvents.Confirmed(order, Guid.CreateVersion7(), At.AddMinutes(2));
        await projection.HandleAsync(stranger, TestContext.Current.CancellationToken);

        log.Warnings.ShouldHaveSingleItem().ShouldBe("CustomerMismatch");
    }

    [Fact]
    public async Task Handlers_creating_one_row_at_once_leave_one_row_and_every_fact()
    {
        // MERGE's HOLDLOCK is the claim: without it two inserts race and one fails on the key. A deadlock victim
        // is retried, as the endpoint's RetryPolicy retries it (§9.8); a duplicate key is not, so it still fails.
        Guid[] orders = [.. Enumerable.Range(0, 20).Select(_ => Guid.CreateVersion7())];

        await Task.WhenAll(orders.SelectMany(order => new[]
        {
            RetriedOnDeadlockAsync(() => ApplyAsync(OrderEvents.Placed(order, _customer, At))),
            RetriedOnDeadlockAsync(() => ApplyAsync(OrderEvents.Authorised(order, At.AddSeconds(5)))),
            RetriedOnDeadlockAsync(() => ApplyAsync(OrderEvents.Dispatched(order, At.AddDays(1))))
        }));

        foreach (Guid order in orders)
        {
            ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
            row.CustomerId.ShouldBe(_customer);
            row.AuthorisedAt.ShouldBe(At.AddSeconds(5));
            row.DispatchedAt.ShouldBe(At.AddDays(1));
        }
    }

    [Fact]
    public async Task The_second_line_carrying_event_writes_no_lines()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At));
        await ApplyAsync(
            OrderEvents.Confirmed(
                order,
                _customer,
                At.AddMinutes(1),
                [
                    new ConfirmedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 1m),
                    new ConfirmedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 2, 2m)
                ]));

        ProjectedLine line = (await fixture.LinesAsync(order)).ShouldHaveSingleItem();
        line.ProductId.ShouldBe(OrderEvents.Lamp);
    }

    [Fact]
    public async Task A_repeated_product_keeps_both_lines()
    {
        // Keyed by position, since nothing in PlacedLine promises a product appears once.
        Guid order = Guid.CreateVersion7();
        OrderPlaced placed = OrderEvents.Placed(order, _customer, At) with
        {
            Lines =
            [
                new PlacedLine(Guid.CreateVersion7(), OrderEvents.Lamp, "C62", 1, 19.99m),
                new PlacedLine(Guid.CreateVersion7(), OrderEvents.Lamp, "C62", 2, 19.99m)
            ]
        };

        await ApplyAsync(placed);

        (await fixture.LinesAsync(order)).Select(l => (l.LineNumber, l.Quantity)).ShouldBe([(1, 1m), (2, 2m)]);
    }

    [Theory]
    [InlineData(CancelOrigins.User, CancelReasons.PaymentDeclined, BuyerStatuses.Cancelled)]
    [InlineData(CancelOrigins.Workflow, CancelReasons.StockTimeout, BuyerStatuses.OutOfStock)]
    [InlineData(CancelOrigins.Workflow, CancelReasons.PaymentTimeout, BuyerStatuses.Declined)]
    [InlineData(null, CancelReasons.PaymentDeclined, BuyerStatuses.Cancelled)]
    public async Task The_cancellation_member_is_stored_as_the_map_decides(
        string? origin,
        string reason,
        string member)
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Cancelled(order, _customer, At, reason, origin));

        (await fixture.OrderAsync(order)).ShouldNotBeNull().CancelOutcome.ShouldBe(member);
    }

    [Theory]
    [InlineData(BuyerStatuses.Cancelled)]
    [InlineData(BuyerStatuses.OutOfStock)]
    [InlineData(BuyerStatuses.Declined)]
    public async Task The_schema_admits_every_member_the_map_produces(string member) =>
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.Orders (OrderId, CancelledAt, CancelOutcome, FirstSeenAt, AsOf)
            VALUES ({0}, SYSDATETIMEOFFSET(), {1}, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            """,
            Guid.CreateVersion7(),
            member);

    [Fact]
    public async Task The_schema_refuses_a_member_the_map_never_produces()
    {
        Exception refused = await Should.ThrowAsync<Exception>(() =>
            fixture.ExecuteAsync(
                """
                INSERT INTO bff.Orders (OrderId, CancelledAt, CancelOutcome, FirstSeenAt, AsOf)
                VALUES ({0}, SYSDATETIMEOFFSET(), {1}, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
                """,
                Guid.CreateVersion7(),
                "refunded"));

        refused.Message.ShouldContain("CK_Orders_CancelOutcome");
    }

    [Fact]
    public async Task A_tracking_number_past_its_column_is_dropped_and_the_step_kept()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Dispatched(order, At, new string('Z', ProjectionLimits.TrackingNumberMaxLength + 1)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull(
            "a value that cannot fit is dropped, never faulted on, or the endpoint stalls on it");
        row.DispatchedAt.ShouldBe(At);
        row.TrackingNumber.ShouldBeNull();
    }

    [Theory]
    [InlineData("https://evil.example/track")]
    [InlineData("TRK@evil.example")]
    public async Task A_tracking_number_outside_the_contracts_alphabet_is_dropped_and_the_step_kept(string tracking)
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Dispatched(order, At, tracking));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull(
            "the customer's view would show it as a link, so it is dropped like a value that cannot fit (ADR-084)");
        row.DispatchedAt.ShouldBe(At);
        row.TrackingNumber.ShouldBeNull();
    }

    [Fact]
    public async Task A_blank_tracking_number_is_not_stored_and_a_later_real_one_is()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Dispatched(order, At, "   "));
        await ApplyAsync(OrderEvents.Delivered(order, At.AddMinutes(1)));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.DispatchedAt.ShouldBe(At);
        row.TrackingNumber.ShouldBe(OrderEvents.TrackingNumber, "a stored blank would hold the column against it");
    }

    [Fact]
    public async Task A_blank_currency_is_not_stored_and_takes_its_total_with_it()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At) with { Currency = "   " });

        ProjectedOrder placed = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        placed.Currency.ShouldBeNull();
        placed.TotalAmount.ShouldBeNull("CK_Orders_Total refuses a total stored without its currency");

        await ApplyAsync(OrderEvents.Confirmed(order, _customer, At.AddMinutes(1)));

        ProjectedOrder confirmed = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        confirmed.Currency.ShouldBe(OrderEvents.Currency, "a stored blank would hold the column against it");
        confirmed.TotalAmount.ShouldBe(OrderEvents.Total);
    }

    [Fact]
    public async Task An_action_is_kept_as_its_kind_and_expiry_and_moves_as_of()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));
        ProjectedOrder placed = (await fixture.OrderAsync(order)).ShouldNotBeNull();

        await ApplyAsync(OrderEvents.ActionRequired(order, At.AddMinutes(1), "display"));

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.PaymentActionKind.ShouldBe("display");
        row.PaymentActionExpiresAt.ShouldBe(At.AddMinutes(16));
        row.AsOf.ShouldBeGreaterThan(placed.AsOf, "the stream sends a row whose AsOf moved, so the client is told");
    }

    [Fact]
    public async Task A_payment_due_on_delivery_shows_no_amount_held_until_it_is_collected()
    {
        // ADR-271: the event says the order may go ahead, and nothing was held for it.
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));

        await ApplyAsync(OrderEvents.Authorised(order, At.AddMinutes(1)) with { OnDelivery = true });

        ProjectedOrder due = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        due.AuthorisedAt.ShouldBeNull();
        due.AuthorisedAmount.ShouldBeNull();

        await ApplyAsync(OrderEvents.Captured(order, At.AddDays(2)));

        (await fixture.OrderAsync(order)).ShouldNotBeNull().CapturedAmount.ShouldBe(OrderEvents.Total);
    }

    [Fact]
    public async Task A_capture_is_kept_once_with_its_currency_and_a_second_changes_nothing()
    {
        // ADR-257: the first capture is the only one Payments publishes for an order.
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Captured(order, At));
        await ApplyAsync(OrderEvents.Captured(order, At.AddMinutes(1)) with { Amount = 1m });

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CapturedAt.ShouldBe(At);
        row.CapturedAmount.ShouldBe(OrderEvents.Total);
        row.PaymentCurrency.ShouldBe(OrderEvents.Currency);
        row.AuthorisedAt.ShouldBeNull("a capture may arrive before the authorisation it followed");
    }

    [Fact]
    public async Task A_supplements_capture_is_not_the_orders_own_whichever_arrives_first()
    {
        Guid order = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Placed(order, _customer, At));

        await ApplyAsync(OrderEvents.Captured(order, At.AddMinutes(2)) with { Amount = 5.25m, Sequence = 1 });
        (await fixture.OrderAsync(order)).ShouldNotBeNull().CapturedAmount.ShouldBeNull();

        await ApplyAsync(OrderEvents.Captured(order, At.AddMinutes(1)));

        (await fixture.OrderAsync(order)).ShouldNotBeNull().CapturedAmount.ShouldBe(OrderEvents.Total);
    }

    [Theory]
    [InlineData("Authorised")]
    [InlineData("Refunded")]
    public async Task A_capture_no_response_shows_leaves_as_of_where_it_was(string before)
    {
        // ADR-261: a client that hears a moved AsOf reads the order again, and would find it as it was.
        Guid order = Guid.CreateVersion7();
        await EventAsync("Placed", order);
        await EventAsync(before, order);
        DateTimeOffset asOf = (await fixture.OrderAsync(order)).ShouldNotBeNull().AsOf;

        await EventAsync("Captured", order);

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        row.CapturedAmount.ShouldBe(OrderEvents.Total);
        row.AsOf.ShouldBe(asOf);
    }

    [Fact]
    public async Task A_capture_that_gives_the_payment_its_currency_moves_as_of()
    {
        // Ahead of the authorisation it followed, it is what makes the response's payment part appear.
        Guid order = Guid.CreateVersion7();
        await EventAsync("Placed", order);
        DateTimeOffset asOf = (await fixture.OrderAsync(order)).ShouldNotBeNull().AsOf;

        await EventAsync("Captured", order);

        (await fixture.OrderAsync(order)).ShouldNotBeNull().AsOf.ShouldBeGreaterThan(asOf);
    }

    [Fact]
    public async Task The_newest_receipt_is_kept_whichever_order_they_arrive_in()
    {
        // ADR-366: a refund's receipt follows the sale's, and each queue delivers in any order.
        Guid order = Guid.CreateVersion7();
        await EventAsync("Placed", order);

        await ApplyAsync(OrderEvents.ReceiptIssued(order, At.AddDays(1)));
        ProjectedOrder first = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        first.ReceiptIssuedAt.ShouldBe(At.AddDays(1));

        await ApplyAsync(OrderEvents.ReceiptIssued(order, At));
        (await fixture.OrderAsync(order)).ShouldBe(first, "an older receipt moves neither the instant nor AsOf");

        await ApplyAsync(OrderEvents.ReceiptIssued(order, At.AddDays(2)));
        ProjectedOrder second = (await fixture.OrderAsync(order)).ShouldNotBeNull();
        second.ReceiptIssuedAt.ShouldBe(At.AddDays(2));
        second.AsOf.ShouldBeGreaterThan(first.AsOf);
    }

    [Fact]
    public async Task An_action_of_a_kind_no_client_knows_is_dropped()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.ActionRequired(order, At, "qr"));

        (await fixture.OrderAsync(order)).ShouldBeNull("a kind outside the two is dropped, never faulted on");
    }

    [Fact]
    public async Task A_payment_whose_currency_cannot_be_stored_writes_nothing()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Authorised(order, At) with { Currency = "POUNDS" });

        (await fixture.OrderAsync(order)).ShouldBeNull(
            "an amount without its currency is a number the client cannot render, and the schema refuses one");
    }

    [Fact]
    public async Task An_order_whose_currency_cannot_be_stored_keeps_its_owner_and_lines_and_drops_its_total()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Placed(order, _customer, At) with { Currency = "POUNDS" });

        ProjectedOrder row = (await fixture.OrderAsync(order)).ShouldNotBeNull(
            "a value that cannot fit is dropped, never faulted on, or the endpoint stalls on it");
        row.CustomerId.ShouldBe(_customer);
        row.Currency.ShouldBeNull();
        row.TotalAmount.ShouldBeNull("CK_Orders_Total refuses a total stored without its currency");
        (await fixture.LinesAsync(order)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_later_name_replaces_an_earlier_one_and_an_earlier_one_does_not()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Published(product, "Walnut desk lamp", At));
        await ApplyAsync(OrderEvents.Published(product, "Oak desk lamp", At.AddDays(1)));
        await ApplyAsync(OrderEvents.Published(product, "Pine desk lamp", At.AddHours(1)));

        (await fixture.ScalarAsync<string>("SELECT Value = Name FROM bff.Products WHERE ProductId = {0}", product))
            .ShouldBe("Oak desk lamp", "Catalog's one clock mints every OccurredAt here (§10.7)");
    }

    [Fact]
    public async Task A_name_past_its_column_is_not_written()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Published(product, new string('n', ProjectionLimits.ProductNameMaxLength + 1), At));

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.Products WHERE ProductId = {0}", product))
            .ShouldBe(0, "a line with no name reads productName null (E.6.10), which beats a stalled endpoint");
    }

    [Fact]
    public async Task A_rename_replaces_the_name_and_every_locale_s_and_an_earlier_publication_does_not()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Published(product, "Walnut desk lamp", At) with
            {
                Names = new Dictionary<string, string> { ["de"] = "Nussbaum-Schreibtischlampe", ["fr"] = "Lampe" }
            });
        await ApplyAsync(
            OrderEvents.Renamed(
                product,
                "Oak desk lamp",
                At.AddDays(1),
                new Dictionary<string, string> { ["de"] = "Eichen-Schreibtischlampe" }));
        await ApplyAsync(OrderEvents.Published(product, "Pine desk lamp", At.AddHours(1)));

        (await fixture.ScalarAsync<string>("SELECT Value = Name FROM bff.Products WHERE ProductId = {0}", product))
            .ShouldBe("Oak desk lamp", "ADR-075's stamps order a product's events, whichever queue carried them");
        (await NamesAsync(product)).ShouldBe(
            ["de=Eichen-Schreibtischlampe"],
            "the names arrive whole, so a locale the rename leaves out is gone");
    }

    [Fact]
    public async Task A_rename_before_its_publication_writes_the_row_and_the_publication_changes_nothing()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Renamed(
                product,
                "Oak desk lamp",
                At.AddDays(1),
                new Dictionary<string, string> { ["de"] = "Eichen-Schreibtischlampe" }));
        await ApplyAsync(
            OrderEvents.Published(product, "Walnut desk lamp", At) with
            {
                Names = new Dictionary<string, string> { ["fr"] = "Lampe" }
            });

        (await fixture.ScalarAsync<string>("SELECT Value = Name FROM bff.Products WHERE ProductId = {0}", product))
            .ShouldBe("Oak desk lamp");
        (await NamesAsync(product)).ShouldBe(["de=Eichen-Schreibtischlampe"]);
    }

    [Fact]
    public async Task A_republished_publication_at_the_row_s_own_stamp_fills_the_locales_an_older_release_left_out()
    {
        Guid product = Guid.CreateVersion7();

        // What a replica of the release before writes: the name and its stamp, and no locale.
        await fixture.ExecuteAsync(
            "INSERT INTO bff.Products (ProductId, Name, PublishedAt) VALUES ({0}, 'Walnut desk lamp', {1})",
            product,
            At);
        await ApplyAsync(
            OrderEvents.Published(product, "Walnut desk lamp", At) with
            {
                Names = new Dictionary<string, string> { ["de"] = "Nussbaum-Schreibtischlampe" }
            });

        (await NamesAsync(product)).ShouldBe(
            ["de=Nussbaum-Schreibtischlampe"],
            "ADR-090's republish stamps a publication as it was first stamped");
    }

    [Fact]
    public async Task A_locale_or_a_localised_name_past_its_column_is_dropped_alone()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(
            OrderEvents.Renamed(
                product,
                "Oak desk lamp",
                At,
                new Dictionary<string, string>
                {
                    ["de"] = "Eichen-Schreibtischlampe",
                    [new string('x', ProjectionLimits.LocaleMaxLength + 1)] = "Lamp",
                    ["fr"] = new string('n', ProjectionLimits.ProductNameMaxLength + 1),
                    ["it"] = " "
                }));

        (await NamesAsync(product)).ShouldBe(
            ["de=Eichen-Schreibtischlampe"],
            "a locale that cannot be stored reads the product's own name, which beats a stalled endpoint");
    }

    [Fact]
    public async Task A_rename_whose_name_cannot_be_stored_changes_nothing()
    {
        Guid product = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Published(product, "Walnut desk lamp", At));
        await ApplyAsync(
            OrderEvents.Renamed(
                product,
                new string('n', ProjectionLimits.ProductNameMaxLength + 1),
                At.AddDays(1),
                new Dictionary<string, string> { ["de"] = "Eichen-Schreibtischlampe" }));

        (await fixture.ScalarAsync<string>("SELECT Value = Name FROM bff.Products WHERE ProductId = {0}", product))
            .ShouldBe("Walnut desk lamp");
        (await NamesAsync(product)).ShouldBeEmpty();
    }

    private async Task<string[]> NamesAsync(Guid product) =>
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = COALESCE(STRING_AGG(Locale + '=' + Name, '|') WITHIN GROUP (ORDER BY Locale), '')
            FROM bff.ProductNames
            WHERE ProductId = {0}
            """,
            product)).Split('|', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>SQL Server's deadlock-victim error, which the endpoint's retry absorbs.</summary>
    private const int DeadlockVictim = 1205;

    /// <summary>The endpoint's retry count, spaced as its ladder is, so contenders stop colliding in step.</summary>
    /// <remarks>Jittered milliseconds, not §9.8's seconds, since sixty writers here would wait minutes.</remarks>
    private static async Task RetriedOnDeadlockAsync(Func<Task> apply)
    {
        for (int retry = 0; ; retry++)
        {
            try
            {
                await apply();
                return;
            }
            catch (SqlException e) when (e.Number == DeadlockVictim && retry < RetryPolicy.RetryLimit)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(20, 120) * (1 << retry)));
            }
        }
    }

    /// <summary>Every handler the host registers for <typeparamref name="T"/>, as the consumer runs them.</summary>
    private async Task ApplyAsync<T>(T message)
        where T : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IIntegrationEventHandler<T>[] handlers = [.. scope.ServiceProvider.GetServices<IIntegrationEventHandler<T>>()];
        handlers.ShouldNotBeEmpty($"no handler for {typeof(T).Name}: §6.2's scan did not reach it");

        foreach (IIntegrationEventHandler<T> handler in handlers)
            await handler.HandleAsync(message, TestContext.Current.CancellationToken);
    }

    private Task EventAsync(string name, Guid order, TimeSpan later = default)
    {
        DateTimeOffset at = At + later;

        return name switch
        {
            "Placed" => ApplyAsync(OrderEvents.Placed(order, _customer, at)),
            "PlacedInParts" => ApplyAsync(
                OrderEvents.PlacedInParts(order, _customer, at) with { PriceHeldUntil = at.AddMinutes(10) }),
            "PriceHoldExtended" => ApplyAsync(
                OrderEvents.PriceHoldExtended(order, at.AddMinutes(1), at.AddMinutes(20))),
            "PriceProposed" => ApplyAsync(OrderEvents.PriceProposed(order, at.AddMinutes(1))),
            "PriceProposalClosed" => ApplyAsync(OrderEvents.PriceProposalClosed(order, at.AddMinutes(2))),
            "Repriced" => ApplyAsync(OrderEvents.Repriced(order, at.AddMinutes(2))),
            "Confirmed" => ApplyAsync(OrderEvents.Confirmed(order, _customer, at.AddMinutes(1))),
            "Amended" => ApplyAsync(OrderEvents.Amended(order, at.AddMinutes(2))),
            "Packed" => ApplyAsync(OrderEvents.Packed(order, at.AddMinutes(2))),
            "Cancelled" => ApplyAsync(
                OrderEvents.Cancelled(
                    order,
                    _customer,
                    at.AddMinutes(2),
                    CancelReasons.PaymentDeclined,
                    CancelOrigins.Workflow)),
            "Authorised" => ApplyAsync(OrderEvents.Authorised(order, at.AddMinutes(3))),
            "ActionRequired" => ApplyAsync(OrderEvents.ActionRequired(order, at.AddMinutes(3))),
            "Captured" => ApplyAsync(OrderEvents.Captured(order, at.AddMinutes(4))),
            "Refunded" => ApplyAsync(OrderEvents.Refunded(order, at.AddMinutes(4))),
            "Dispatched" => ApplyAsync(OrderEvents.Dispatched(order, at.AddMinutes(5))),
            "Delivered" => ApplyAsync(OrderEvents.Delivered(order, at.AddMinutes(6))),
            "ReceiptIssued" => ApplyAsync(OrderEvents.ReceiptIssued(order, at.AddMinutes(7))),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "not one of the order's events")
        };
    }

    /// <summary>The names of the warnings a handler logs, which is all a mismatch leaves behind.</summary>
    private sealed class WarningLog : ILogger<OrderProjection>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(eventId.Name ?? "");
        }
    }
}
