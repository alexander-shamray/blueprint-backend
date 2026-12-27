using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Domain;
using Shouldly;
using Xunit;

namespace Platform.IntegrationTests.Journey;

/// <summary>A customer erased and nothing personal left in any store but the ones the register names (§11.7).</summary>
/// <remarks>
/// The proof is the scan after the erasure, not the holders' own suites, which cannot show the set complete (ADR-092).
/// The scan before it is the control: a search that finds nothing proves nothing until it finds something.
/// </remarks>
[Collection(nameof(JourneyCollection))]
public sealed class ErasureJourney(FirstJurisdictionWorld world)
{
    private const decimal UnitPrice = 19.90m;

    /// <summary>
    /// The holdings docs/personal-data.md calls lifetime only: the id in the payloads of Ordering's order events, in
    /// the request Privacy broadcast (ADR-092), and as the caller in the key of Ordering's <c>PlaceOrder</c> marker.
    /// </summary>
    private static readonly string[] LifetimeOnly =
    [
        "Ordering.ordering.OutboxMessages",
        "Privacy.privacy.OutboxMessages",
        "Ordering.ordering.IdempotencyMarkers"
    ];

    /// <summary>What a customer who ordered and was delivered to is held in before anyone asks for erasure.</summary>
    private static readonly string[] HoldersOfACustomer =
    [
        "Ordering.ordering.Orders",
        "Ordering.ordering.Carts",
        "Ordering.ordering.SharedCarts",
        "Ordering.ordering.ReturnedCarts",
        "Ordering.ordering.RegularPurchases",
        "Ordering.ordering.RegularPurchaseOptOuts",
        "Ordering.ordering.RunningOutReminders",
        "Payments.payments.PaymentOrders",
        "Shipping.shipping.DeliveryAddresses",
        "Notifications.notifications.ContactRecords",
        "Notifications.notifications.NotificationLog",
        "Notifications.notifications.OrderRecords",
        "Ordering.ordering.OrderSummaries",
        "Bff.bff.Orders",
        "Receipts.receipts.Orders"
    ];

    [Fact]
    public async Task A_customer_is_erased_from_every_store_and_every_holder_says_so()
    {
        Guid product = await world.PublishProductAsync(UnitPrice);
        await world.StockAsync(product, 10);

        JourneyOrder order = await world.PlaceAsync(product, 1, UnitPrice);
        await Convergence.UntilAsync(
            async () =>
                (await world.NoticesAsync(order)).Count(n => n.EndsWith(":Sent", StringComparison.Ordinal)) == 5 &&
                await world.AnyAsync(
                    JourneyWorld.Bff,
                    """
                    SELECT 1
                    FROM bff.Orders
                    WHERE CustomerId = @p0
                        AND DeliveredAt IS NOT NULL
                    """,
                    order.Customer),
            Deadlines.Journey,
            "the order delivered, its five notices sent and the buyer's list showing it delivered");

        await FillCartAsync(order.Customer, product);
        await ShareCartAsync(order.Customer, product);
        (await HoldRegularPurchasesAsync(order.Customer, product)).ShouldBe(1);

        string[] needles = [order.Customer.ToString("D"), order.Customer.ToString("N")];

        // A new database fails here until someone has decided what the choreography owes it.
        (await world.DatabasesAsync()).ShouldBe(
            [
                "Bff",
                "Catalog",
                "Inventory",
                "Notifications",
                "Ordering",
                "Payments",
                "Privacy",
                "Receipts",
                "Shipping"
            ]);

        IReadOnlySet<string> before = await world.HoldingAsync(needles);
        HoldersOfACustomer.Except(before).ShouldBeEmpty("the scan must find a customer where one is held");

        Guid request = await RaiseAsync(order.Customer);
        await Convergence.UntilAsync(
            async () => await world.ScalarAsync<string?>(
                JourneyWorld.Privacy,
                "SELECT Status FROM privacy.ErasureRequests WHERE RequestId = @p0",
                request) == "Closed",
            Deadlines.Legs(4),
            "the six holders answering and Privacy closing the request");

        IReadOnlySet<string> after = await world.HoldingAsync(needles);
        string[] unexpected =
        [
            .. after.Except(LifetimeOnly)
        ];
        unexpected.ShouldBeEmpty(
            "nothing but a holding the register names as lifetime only may still hold the customer");

        await AssertEveryHolderLeftItsAuditRowAsync(request, order.Customer);
        (await world.DeadLettersAsync()).ShouldBeEmpty("no message of the choreography was parked unanswered");
    }

    /// <summary>One audit row per holder, each carrying the hash and never the id, and the request closed on all
    /// six.</summary>
    private async Task AssertEveryHolderLeftItsAuditRowAsync(Guid request, Guid customer)
    {
        string hash = PersonalDataErasure.HashSubject(request, customer);

        foreach ((string database, string schema) in new[]
        {
            (JourneyWorld.Ordering, "ordering"),
            (JourneyWorld.Payments, "payments"),
            (JourneyWorld.Shipping, "shipping"),
            (JourneyWorld.Notifications, "notifications"),
            (JourneyWorld.Bff, "bff"),
            (JourneyWorld.Receipts, "receipts")
        })
        {
            (await world.ScalarAsync<string?>(
                database,
                $"SELECT SubjectHash FROM {schema}.PersonalDataErasures WHERE RequestId = @p0",
                request)).ShouldBe(hash, $"{database} left an audit row carrying the hash");
        }

        (await world.ScalarAsync<string?>(
            JourneyWorld.Privacy,
            "SELECT SubjectHash FROM privacy.ErasureRequests WHERE RequestId = @p0",
            request)).ShouldBe(hash);
        (await world.ScalarAsync<int>(
            JourneyWorld.Privacy,
            """
            SELECT COUNT(*)
            FROM privacy.ErasureRequests
            WHERE RequestId = @p0
                AND SubjectId IS NULL
            """,
            request)).ShouldBe(1, "the closed request no longer holds the customer's id");
        (await world.ColumnAsync(
            JourneyWorld.Privacy,
            """
            SELECT Responder
            FROM privacy.ErasureCompletions
            WHERE RequestId = @p0
                AND Counted = 1
            """,
            request)).ShouldBe(
                ["bff", "notifications", "ordering", "payments", "receipts", "shipping"],
                ignoreOrder: true);
    }

    /// <summary>The customer starting on a next order they never place.</summary>
    private async Task FillCartAsync(Guid customer, Guid product)
    {
        using HttpClient ordering = JourneyWorld.ClientFor(world.OrderingHost, customer, "orders:write");

        (await ordering.PutAsJsonAsync(
            $"/v1/cart/lines/{product}",
            new { quantity = 1, currency = world.Jurisdiction.Currency },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
    }

    /// <summary>The customer's cart shared with somebody, who returns it edited (ADR-355).</summary>
    private async Task ShareCartAsync(Guid customer, Guid product)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient sender = JourneyWorld.ClientFor(world.OrderingHost, customer, "orders:write");
        using HttpClient recipient = JourneyWorld.ClientFor(world.OrderingHost, Guid.CreateVersion7(), "orders:write");

        HttpResponseMessage shared = await sender.PostAsync("/v1/cart/share", null, ct);
        shared.EnsureSuccessStatusCode();
        string token = (await shared.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString()!;

        recipient.DefaultRequestHeaders.Add("X-Shared-Cart", token);
        (await recipient.PostAsJsonAsync("/v1/cart/copy", new { replace = false }, ct)).EnsureSuccessStatusCode();
        (await recipient.PutAsJsonAsync(
            $"/v1/cart/lines/{product}",
            new { quantity = 2, currency = world.Jurisdiction.Currency },
            ct)).EnsureSuccessStatusCode();
        (await recipient.PostAsync("/v1/cart/copy/return", null, ct)).EnsureSuccessStatusCode();
    }

    /// <summary>A profile and the choice to have none, by SQL: the profile takes days of orders to build, and the
    /// choice deletes it (ADR-353).</summary>
    private Task<int> HoldRegularPurchasesAsync(Guid customer, Guid product) =>
        world.ScalarAsync<int>(
            JourneyWorld.Ordering,
            """
            INSERT INTO ordering.RegularPurchases
                (CustomerId, ProductId, PurchaseDays, FirstBoughtAt, LastBoughtAt, LastQuantity, RunsOutAt)
            VALUES (@p0, @p1, 3, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1, SYSDATETIMEOFFSET());

            INSERT INTO ordering.RegularPurchaseOptOuts (CustomerId, SwitchedOffAt, ErasedUnder)
            VALUES (@p0, SYSDATETIMEOFFSET(), '[]');

            INSERT INTO ordering.RunningOutReminders (CustomerId, LastBoughtAt)
            VALUES (@p0, SYSDATETIMEOFFSET());

            SELECT COUNT(*) FROM ordering.RegularPurchases WHERE CustomerId = @p0;
            """,
            customer,
            product);

    /// <summary>A staff principal raising the request through Privacy's own route (§11.7).</summary>
    private async Task<Guid> RaiseAsync(Guid subject)
    {
        using HttpClient privacy = JourneyWorld.ClientFor(world.PrivacyHost, Guid.CreateVersion7(), "privacy:erase");
        HttpResponseMessage raised = await privacy.PostAsJsonAsync(
            "/v1/privacy/erasure-requests",
            new { subjectId = subject },
            TestContext.Current.CancellationToken);

        raised.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await raised.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
    }
}
