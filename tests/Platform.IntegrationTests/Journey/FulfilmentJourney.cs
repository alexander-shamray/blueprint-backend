using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Notifications.Application.Rendering;
using Notifications.TestSupport;
using Ordering.Application.Tests;
using Shouldly;
using WireMock.Logging;
using WireMock.Server;
using Xunit;

namespace Platform.IntegrationTests.Journey;

/// <summary>An order fulfilled across the services, every notice it owes sent and its receipt issued (§12.1).</summary>
/// <remarks>
/// Run under two deployments' answers that share no value (ADR-053): what differs between the runs is the proof
/// that no service holds a country, language, zone or currency it was not given.
/// </remarks>
public abstract class FulfilmentJourney(JourneyWorld world)
{
    private const decimal UnitPrice = 19.90m;
    private const int Quantity = 2;
    private const int Stocked = 10;

    [Fact]
    [Covers("Initial", "OrderPlaced")]
    [Covers("AwaitingStock", "StockReserved")]
    [Covers("AwaitingPayment", "PaymentAuthorised")]
    [Covers("AwaitingConfirmation", "OrderConfirmed")]
    [Covers("Confirmed", "ShipmentDispatched")]
    public async Task An_order_is_placed_fulfilled_delivered_and_told_under_the_deployments_own_answers()
    {
        Jurisdiction here = world.Jurisdiction;
        Guid product = await world.PublishProductAsync(UnitPrice);
        await world.StockAsync(product, Stocked);

        DateTimeOffset placedAfter = DateTimeOffset.UtcNow;
        JourneyOrder order = await world.PlaceAsync(product, Quantity, UnitPrice);
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await trace.UntilAsync(
            s => s is
            {
                OrderStatus: "Shipped",
                SagaState: OrderSnapshot.None,
                ShipmentStatus: "Delivered",
                PaymentStatus: "Captured",
                Reserved: 0
            },
            Deadlines.Confirmed + Deadlines.Dispatched + Deadlines.Delivered,
            "the order shipped, its shipment delivered, its saga finished, its reservation consumed and its " +
            "money taken on the despatch (ADR-257)");

        OrderSnapshot done = trace.Latest!;
        done.Available.ShouldBe(Stocked - Quantity, "the two units left stock for good");
        trace.ShouldHaveBeenLegal();

        await Convergence.UntilAsync(
            async () => (await world.NoticesAsync(order)).Count(n => n.EndsWith(":Sent", StringComparison.Ordinal)) ==
                5,
            Deadlines.Notified,
            "the five notices the order owes sent");
        DateTimeOffset deliveredBefore = DateTimeOffset.UtcNow;

        (await world.NoticesAsync(order)).ShouldBe(
            [
                $"{TemplateKeys.OrderPlaced}:Sent",
                $"{TemplateKeys.OrderConfirmed}:Sent",
                $"{TemplateKeys.ShipmentDispatched}:Sent",
                $"{TemplateKeys.ShipmentDelivered}:Sent",
                $"{TemplateKeys.ReceiptIssued}:Sent"
            ],
            ignoreOrder: true);

        AssertPaymentWasAskedOnce(order, here);
        AssertCarrierWasGivenTheAddress(order, here);
        await AssertTheCustomerWasToldAsync(order, here, placedAfter, deliveredBefore);
        await AssertReceiptsWereIssuedAsync(order, $"Sale:{Money(order.Total)}");
    }

    [Fact]
    public async Task A_despatched_order_refunded_in_two_parts_is_told_twice_and_its_buyer_reads_the_sum()
    {
        // ADR-258: each refund has its own id, so the second is neither a repeat of the first nor lost after it.
        Guid product = await world.PublishProductAsync(UnitPrice);
        await world.StockAsync(product, Stocked);
        JourneyOrder order = await world.PlaceAsync(product, Quantity, UnitPrice);
        await using OrderTrace trace = OrderTrace.Start(world, order, Stocked);

        await trace.UntilAsync(
            s => s is { PaymentStatus: "Captured" },
            Deadlines.Confirmed + Deadlines.Dispatched,
            "the order's money taken on its despatch (ADR-257)");

        using HttpClient payments =
            JourneyWorld.ClientFor(world.PaymentsHost, Guid.CreateVersion7(), "payments:admin");
        decimal[] parts = [UnitPrice, order.Total - UnitPrice];

        foreach (decimal amount in parts)
        {
            using HttpResponseMessage answer = await payments.PostAsJsonAsync(
                $"/v1/payments/{order.Id}/refunds",
                new
                {
                    refundId = Guid.CreateVersion7(),
                    amount,
                    currency = world.Jurisdiction.Currency,
                    reason = "goods_returned"
                },
                TestContext.Current.CancellationToken);
            answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Convergence.UntilAsync(
            async () => (await world.NoticesAsync(order)).Count(n => n == $"{TemplateKeys.PaymentRefunded}:Sent") == 2,
            Deadlines.Notified,
            "a refund notice sent for each of the two refunds");
        await Convergence.UntilAsync(
            async () => await world.ScalarAsync<decimal>(
                JourneyWorld.Bff,
                "SELECT RefundedAmount FROM bff.Orders WHERE OrderId = @p0",
                order.Id) == order.Total,
            Deadlines.Notified,
            "the buyer's order reading the two refunds' sum");

        (await world.ColumnAsync(
                JourneyWorld.Payments,
                "SELECT Status FROM payments.Refunds WHERE OrderId = @p0",
                order.Id))
            .ShouldBe(["Succeeded", "Succeeded"]);
        (await world.ScalarAsync<int>(
                JourneyWorld.Bff,
                "SELECT COUNT(*) FROM bff.OrderRefunds WHERE OrderId = @p0",
                order.Id))
            .ShouldBe(2);
        await AssertReceiptsWereIssuedAsync(
            order,
            [$"Sale:{Money(order.Total)}", .. parts.Select(amount => $"Refund:{Money(amount)}")]);
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>The receipts the order owes, each issued and announced, whichever of its events came first
    /// (ADR-354, ADR-357).</summary>
    private async Task AssertReceiptsWereIssuedAsync(JourneyOrder order, params string[] expected)
    {
        Task<IReadOnlyList<string>> IssuedAsync() => world.ColumnAsync(
            JourneyWorld.Receipts,
            """
            SELECT CONCAT(Kind, ':', CAST(Amount AS decimal(18, 2)))
            FROM receipts.Receipts
            WHERE OrderId = @p0
                AND Currency = @p1
                AND State = 'Issued'
            """,
            order.Id,
            world.Jurisdiction.Currency);

        await Convergence.UntilAsync(
            async () => (await IssuedAsync()).Count >= expected.Length,
            Deadlines.Notified,
            "a receipt issued for the sale and for each refund");
        (await IssuedAsync()).ShouldBe(expected, ignoreOrder: true);

        await Convergence.UntilAsync(
            () => world.AnyAsync(
                JourneyWorld.Receipts,
                "SELECT 1 FROM receipts.OutboxMessages HAVING COUNT(ProcessedAt) = COUNT(*)"),
            Deadlines.Notified,
            "Receipts' own account publishing each of them (ADR-036)");
        await Convergence.UntilAsync(
            async () => await world.AnyAsync(
                JourneyWorld.Bff,
                "SELECT 1 FROM bff.Orders WHERE OrderId = @p0 AND ReceiptIssuedAt IS NOT NULL",
                order.Id),
            Deadlines.Notified,
            "the buyer's order saying a receipt was issued (ADR-366)");
        await AssertTheCustomerReadsThemAsync(order, expected.Length);
    }

    /// <summary>The customer's own read answers every receipt; another customer's finds no order (ADR-366).</summary>
    private async Task AssertTheCustomerReadsThemAsync(JourneyOrder order, int receipts)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient own = JourneyWorld.ClientFor(world.ReceiptsHost, order.Customer, "");
        using HttpClient other = JourneyWorld.ClientFor(world.ReceiptsHost, Guid.CreateVersion7(), "");

        JsonElement answer = await own.GetFromJsonAsync<JsonElement>($"/v1/receipts/{order.Id}", ct);
        answer.GetProperty("receipts").GetArrayLength().ShouldBe(receipts);

        using HttpResponseMessage refused = await other.GetAsync($"/v1/receipts/{order.Id}", ct);
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>One authorisation, for the order's total in its currency's minor units, naming the customer.</summary>
    /// <remarks>
    /// One charge is one idempotency key, as the provider counts it: the adapter resends a request under the same key
    /// when an attempt times out (§9.7), and the simulator, which logs both, would answer both alike.
    /// </remarks>
    private void AssertPaymentWasAskedOnce(JourneyOrder order, Jurisdiction here)
    {
        ILogEntry[] asked =
        [
            .. world.Provider.LogEntries.Where(e =>
                e.RequestMessage?.Body?.Contains(order.Customer.ToString("D"), StringComparison.Ordinal) == true)
        ];

        string[] keys = [.. asked.Select(e => Header(e, "Idempotency-Key")).Distinct(StringComparer.Ordinal)];

        // Passes, so the evidence goes to a file that CI uploads and posts, not to a message nobody reads.
        if (asked.Length > 1 && keys.Length == 1)
            Sightings.Record(
                $"payment-double-send-{order.Id:N}",
                $"{asked.Length} requests under key {keys[0]}; {Describe(asked, world.Provider)}; " +
                world.PaymentsHost.Sends.Describe());

        if (asked.Length == 0 || keys.Length != 1 || keys[0] != $"start:{order.Id}")
            Assert.Fail(
                "one order is one charge, however many times a message was delivered; " +
                Describe(asked, world.Provider) + "; " + world.PaymentsHost.Sends.Describe());

        // A log that saw nothing would make the next failure's message say nothing, so a recorder not wired in fails.
        world.PaymentsHost.Sends.Count.ShouldBeGreaterThanOrEqualTo(
            asked.Length,
            "the client's send log holds every request the provider logged");

        using JsonDocument body = JsonDocument.Parse(asked[0].RequestMessage!.Body!);
        body.RootElement.GetProperty("currency").GetString().ShouldBe(here.Currency);
        body.RootElement.GetProperty("amountMinor").GetInt64().ShouldBe((long)(order.Total * 100m));
    }

    private static string Header(ILogEntry e, string name) =>
        e.RequestMessage?.Headers?.TryGetValue(name, out var values) == true ? string.Join(",", values) : "-";

    /// <summary>
    /// What a failed count needs to tell a real duplicate from a read that came before a delivery settled: each
    /// matching call's time, path, answer, entry id, mapping and trace headers (one request logged twice from two
    /// sent), then every call the server has taken.
    /// </summary>
    private static string Describe(ILogEntry[] matching, WireMockServer server)
    {
        static string One(ILogEntry e) =>
            $"{e.RequestMessage?.DateTime:O} {e.RequestMessage?.Method} {e.RequestMessage?.Path} -> " +
            $"{e.ResponseMessage?.StatusCode} [entry {e.Guid}, mapping {e.MappingGuid}, " +
            $"traceparent {Header(e, "traceparent")}, key {Header(e, "Idempotency-Key")}]";

        ILogEntry[] all = [.. server.LogEntries];

        return $"read at {DateTime.UtcNow:O}; {matching.Length} matching call(s) " +
               $"[{string.Join("; ", matching.Select(One))}]; {all.Length} call(s) on the server " +
               $"[{string.Join("; ", all.Select(One))}]";
    }

    /// <summary>The carrier was booked once, at the address the customer gave, which Ordering alone held.</summary>
    private void AssertCarrierWasGivenTheAddress(JourneyOrder order, Jurisdiction here)
    {
        ILogEntry[] booked =
        [
            .. world.Carrier.LogEntries.Where(e =>
                e.RequestMessage?.Body?.Contains(order.Customer.ToString("N"), StringComparison.Ordinal) == true)
        ];

        if (booked.Length != 1)
            Assert.Fail($"one shipment is one booking; {Describe(booked, world.Carrier)}");

        using JsonDocument body = JsonDocument.Parse(booked[0].RequestMessage!.Body!);
        JsonElement address = body.RootElement.GetProperty("address");
        address.GetProperty("country").GetString().ShouldBe(here.Country);
        address.GetProperty("city").GetString().ShouldBe(here.City);
        address.GetProperty("postalCode").GetString().ShouldBe(here.PostalCode);
    }

    /// <summary>
    /// Five messages to the customer's mailbox, in the deployment's language, with the total as its currency's
    /// minor units write it and the date in the deployment's zone.
    /// </summary>
    private async Task AssertTheCustomerWasToldAsync(
        JourneyOrder order,
        Jurisdiction here,
        DateTimeOffset after,
        DateTimeOffset before)
    {
        IReadOnlyList<MailpitMessage> mail = await world.MailAsync(order);
        mail.Count.ShouldBe(5, "one message per notice, to the mailbox the contact source answered with");

        TemplateSet templates = TemplateSet.Embedded;
        foreach (string key in new[]
        {
            TemplateKeys.OrderPlaced,
            TemplateKeys.OrderConfirmed,
            TemplateKeys.ShipmentDispatched,
            TemplateKeys.ShipmentDelivered,
            TemplateKeys.ReceiptIssued
        })
        {
            Template template = templates.Find(key, templates.CurrentVersion(key), here.Locale)!;
            mail.ShouldContain(
                m => m.Subject == template.Subject,
                $"the {key} notice is written in the customer's language ({here.Locale})");
        }

        CultureInfo culture = CultureInfo.GetCultureInfo(here.Locale);
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(here.TimeZone);
        string[] days =
        [
            .. new[] { after, before }
                .Select(at => TimeZoneInfo.ConvertTime(at, zone).ToString("D", culture))
                .Distinct()
        ];

        string total = order.Total.ToString("N2", culture) + " " + here.Currency;
        foreach (MailpitMessage message in mail)
        {
            message.Text.ShouldContain(order.Id.ToString("D"));
            days.ShouldContain(
                day => message.Text.Contains(day, StringComparison.Ordinal),
                $"the date is written in {here.TimeZone}, the zone the deployment named");
        }

        // The two notices that name an amount, which must agree: the order's total is one number.
        mail.Count(m => m.Text.Contains(total, StringComparison.Ordinal)).ShouldBe(
            2,
            $"the order placed and the order confirmed both say {total}");
    }
}

/// <summary>The journey under the first deployment's answers.</summary>
[Collection(nameof(JourneyCollection))]
public sealed class FirstJurisdictionFulfilment(FirstJurisdictionWorld world) : FulfilmentJourney(world);

/// <summary>The same journey under a second set, which shares no value with the first.</summary>
[Collection(nameof(SecondJurisdictionCollection))]
public sealed class SecondJurisdictionFulfilment(SecondJurisdictionWorld world) : FulfilmentJourney(world);
