using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Common.TestSupport;
using Inventory.TestSupport;
using Shouldly;
using Xunit;
using V2 = Common.Contracts.Inventory.V2;
// Aliased because Common.Application has a DependencyInjection too.
using MessagingRegistration = Inventory.Infrastructure.Messaging.DependencyInjection;

namespace Inventory.Api.Tests;

/// <summary><c>inventory-commands</c> (§9.6) over the real broker, the topology a saga actually sends into.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InventoryCommandEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_reserve_over_the_queue_takes_the_stock_and_stages_StockReserved()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();

        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));

        await EventuallyStatus(order, "Reserved");
        (await Available(product)).ShouldBe(1);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockReserved", StringComparison.Ordinal))
            .ShouldBe(1);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_second_reserve_for_a_Reserved_order_answers_again_and_moves_no_stock()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReserved", StringComparison.Ordinal)),
            expected: 2,
            because: "section 4's table: a Reserved row still answers again");
        (await Available(product)).ShouldBe(1, "the second reserve took no lines");
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal))
            .ShouldBe(1, "the second reserve staged no level");
    }

    [Fact]
    public async Task A_short_reserve_commits_Failed_and_moves_no_stock()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await SeedStock(a, 5);
        await SeedStock(b, 0);
        var order = Guid.CreateVersion7();

        await SendAsync(new ReserveStock(order, [new StockLine(a, 1), new StockLine(b, 1)]));

        await EventuallyStatus(order, "Failed");
        (await Available(a)).ShouldBe(5);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockReservationFailed", StringComparison.Ordinal))
            .ShouldBe(1);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal))
            .ShouldBe(0, "the savepoint rolled the short line's decrement back before anything committed");
    }

    [Fact]
    public async Task A_second_reserve_for_a_Failed_order_answers_again_with_the_same_ids()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await SeedStock(a, 5);
        await SeedStock(b, 0);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(a, 1), new StockLine(b, 1)]));
        await EventuallyStatus(order, "Failed");

        await SendAsync(new ReserveStock(order, [new StockLine(a, 1), new StockLine(b, 1)]));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReservationFailed", StringComparison.Ordinal)),
            expected: 2,
            because: "section 4's table: a Failed row still answers again");
        (await Available(a)).ShouldBe(5, "the second reserve took no lines");
        (await fixture.OutboxAsync())
            .Where(r => r.MessageType.Contains("StockReservationFailed", StringComparison.Ordinal))
            .ShouldAllBe(
                r => r.Payload.Contains(b.ToString(), StringComparison.Ordinal) &&
                    !r.Payload.Contains(a.ToString(), StringComparison.Ordinal),
                "both answers name the line that was short, and neither names the one that was not");
    }

    [Fact]
    public async Task A_release_before_its_reserve_leaves_a_tombstone_that_refuses_the_reserve()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();

        await SendAsync(new ReleaseStock(order));
        await EventuallyStatus(order, "Released");
        await SendAsync(new ReserveStock(order, [new StockLine(product, 1)]));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal)),
            expected: 2,
            because: "ADR-024: the tombstone answers the refused reserve with the same postcondition");
        (await Available(product)).ShouldBe(3, "nothing was held");
        (await fixture.OutboxAsync())
            .ShouldNotContain(r => r.MessageType.Contains("StockReserved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_release_of_a_held_reservation_gives_the_stock_back()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        await SendAsync(new ReleaseStock(order));

        await EventuallyStatus(order, "Released");
        (await Available(product)).ShouldBe(3);
    }

    [Fact]
    public async Task A_release_of_a_failed_reservation_publishes_the_postcondition_and_moves_nothing()
    {
        var a = Guid.CreateVersion7();
        await SeedStock(a, 0);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(a, 1)]));
        await EventuallyStatus(order, "Failed");

        await SendAsync(new ReleaseStock(order));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal)),
            expected: 1,
            because: "section 5's table: a Failed row still answers with the postcondition");
        (await StatusAsync(order)).ShouldBe("Failed");
        (await Available(a)).ShouldBe(0);
    }

    [Fact]
    public async Task A_second_release_of_a_released_reservation_publishes_again_and_returns_nothing_twice()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        await SendAsync(new ReleaseStock(order));
        await EventuallyStatus(order, "Released");

        await SendAsync(new ReleaseStock(order));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal)),
            expected: 2,
            because: "ADR-024's first guarantee holds on the second release as on the first");
        (await Available(product)).ShouldBe(3, "the lines were given back once, not twice");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(ReserveStock))]
    public async Task A_reserve_redelivered_without_its_inbox_row_answers_again_and_takes_no_stock_twice()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        ReserveStock reserve = new(order, [new StockLine(product, 2)]);
        Guid messageId = await SendAsync(reserve);
        await EventuallyStatus(order, "Reserved");

        await RedeliverUnrecordedAsync(reserve, messageId);

        (await Available(product)).ShouldBe(1, "the lines were taken once");
        (await StagedAsync("StockLevelChanged")).ShouldBe(1, "the repeat moved no stock, so staged no level");
        (await StagedAsync("StockReserved")).ShouldBe(2, "section 4's table: a Reserved row answers again");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(V2.ReserveStock))]
    public async Task A_version_2_reserve_takes_the_stock_once_however_often_it_is_delivered()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        V2.ReserveStock reserve = new(order, [new V2.StockLine(product, 2.000m)]);
        Guid messageId = await SendAsync(reserve);
        await EventuallyStatus(order, "Reserved");

        await RedeliverUnrecordedAsync(reserve, messageId);

        (await Available(product)).ShouldBe(1, "the lines were taken once");
        (await StagedAsync("StockReserved")).ShouldBe(2, "section 4's table: a Reserved row answers again");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(ReleaseStock))]
    public async Task A_release_redelivered_without_its_inbox_row_answers_again_and_returns_no_stock_twice()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        ReleaseStock release = new(order);
        Guid messageId = await SendAsync(release);
        await EventuallyStatus(order, "Released");

        await RedeliverUnrecordedAsync(release, messageId);

        (await Available(product)).ShouldBe(3, "the lines were given back once, not twice");
        (await StagedAsync("StockReleased")).ShouldBe(2, "ADR-024's first guarantee: a release answers again");
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(OrderLimits.MaxQuantity + 1, false, 1)]
    [InlineData(1, true, 1)]
    [InlineData(1, false, OrderLimits.MaxLines + 1)]
    public async Task A_malformed_reserve_is_a_contract_fault_and_is_not_retried(
        int quantity,
        bool emptyProduct,
        int lineCount)
    {
        var order = Guid.CreateVersion7();
        StockLine[] lines =
        [
            .. Enumerable
                .Range(0, lineCount)
                .Select(_ => new StockLine(emptyProduct ? Guid.Empty : Guid.CreateVersion7(), quantity))
        ];

        // drain: false, because a message the mapper refuses never reaches the
        // inbox filter and so leaves no row for the default drain to wait on.
        await SendAsync(new ReserveStock(order, lines), drain: false);

        // The sentinel bounds this wait but does not prove order: with no ConcurrentMessageLimit both messages
        // may be in flight, so the malformed send's head start is a bound that tracks the machine.
        var sentinelProduct = Guid.CreateVersion7();
        await SeedStock(sentinelProduct, 1);
        var sentinelOrder = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(sentinelOrder, [new StockLine(sentinelProduct, 1)]));
        await EventuallyStatus(sentinelOrder, "Reserved");

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.Reservations WHERE OrderId = {0}",
                order))
            .ShouldBe(
                0,
                "nothing was written for this order, and the sentinel behind it on the same " +
                "queue was consumed");
    }

    [Fact]
    public async Task A_malformed_release_is_a_contract_fault_and_is_not_retried()
    {
        // Refused by the mapper, whose ContractMappingException is excluded from retry (§9.8), where a validator
        // failure would be retried.
        var order = Guid.Empty;

        await SendAsync(new ReleaseStock(order), drain: false);

        var sentinelProduct = Guid.CreateVersion7();
        await SeedStock(sentinelProduct, 1);
        var sentinelOrder = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(sentinelOrder, [new StockLine(sentinelProduct, 1)]));
        await EventuallyStatus(sentinelOrder, "Reserved");

        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.Reservations WHERE OrderId = {0}",
                order))
            .ShouldBe(
                0,
                "nothing was written for this order, and the sentinel behind it on the same " +
                "queue was consumed");
    }

    [Fact]
    public async Task Two_orders_for_the_last_unit_leave_one_Reserved_and_one_Failed()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 1);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        await Task.WhenAll(
            SendAsync(new ReserveStock(first, [new StockLine(product, 1)])),
            SendAsync(new ReserveStock(second, [new StockLine(product, 1)])));

        await Eventually(
            () => fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.Reservations WHERE OrderId IN ({0}, {1})",
                first,
                second),
            expected: 2,
            because: "both commands are answered");
        string[] statuses = [await StatusAsync(first), await StatusAsync(second)];
        statuses.Count(s => s == "Reserved").ShouldBe(1);
        statuses.Count(s => s == "Failed").ShouldBe(1);
        (await Available(product)).ShouldBe(0);
    }

    // Thin forwarders onto ReservationTestSupport.
    private Task SeedStock(Guid product, int available) =>
        ReservationTestSupport.SeedStock(fixture, product, available);

    private Task<decimal> Available(Guid product) =>
        ReservationTestSupport.Available(fixture, product);

    private Task<string> StatusAsync(Guid orderId) =>
        ReservationTestSupport.StatusAsync(fixture, orderId);

    private Task EventuallyStatus(Guid orderId, string expected) =>
        ReservationTestSupport.EventuallyStatus(fixture, orderId, expected);

    private static Task Eventually(Func<Task<int>> read, int expected, string because) =>
        ReservationTestSupport.Eventually(read, expected, because);

    private Task<Guid> SendAsync<T>(T command, bool drain = true, Guid? id = null)
        where T : class =>
        ReservationTestSupport.SendAsync(fixture, command, drain, id);

    /// <summary>Delivers <paramref name="command"/> again under its own id once its inbox row is gone: the
    /// redelivery a crash after the command's commit leaves to the handler (§9.5).</summary>
    private async Task RedeliverUnrecordedAsync<T>(T command, Guid messageId)
        where T : class
    {
        await fixture.ForgetInboxAsync(messageId, MessagingRegistration.CommandsQueue);

        // Drained, so this returns once the second run has, refused or not.
        await SendAsync(command, id: messageId);
    }

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));
}
