// Removed with: Ordering
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Web.Bff.Orders;
using Web.Bff.Privacy;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-097: a write that names an erased customer is deleted again, whenever the erasure committed.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class ErasedSubjectProjectionTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _subject = Guid.CreateVersion7();
    private readonly Guid _bystander = Guid.CreateVersion7();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.ExecuteAsync("DELETE FROM bff.PersonalDataErasures;");
    }

    public async ValueTask DisposeAsync() =>
        await fixture.ExecuteAsync("DELETE FROM bff.PersonalDataErasures;");

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task An_event_for_an_erased_subject_arriving_after_the_erasure_leaves_no_row(string name)
    {
        Guid order = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();

        // Before the order was placed: no age bounds the read, because the owner anonymises on its own clock.
        await RecordErasureAsync(_subject, At.AddDays(-1));

        await ApplyAsync(name, order, _subject);
        await ApplyAsync(name, bystandersOrder, _bystander);

        (await fixture.OrderAsync(order)).ShouldBeNull("the row was written, then deleted for the erased subject");
        (await fixture.LinesAsync(order)).ShouldBeEmpty("the lines go with their order, by the cascade");
        (await fixture.OrderAsync(bystandersOrder)).ShouldNotBeNull().CustomerId.ShouldBe(_bystander);
    }

    [Fact]
    public async Task The_projection_stores_the_requests_an_order_was_placed_after()
    {
        Guid order = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IIntegrationEventHandler<OrderPlaced> projection = scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<OrderPlaced>>()
            .Single(h => h is OrderProjection);

        CancellationToken ct = TestContext.Current.CancellationToken;
        await projection.HandleAsync(OrderEvents.Placed(order, _subject, At, [request]), ct);
        await projection.HandleAsync(OrderEvents.Placed(bystandersOrder, Guid.CreateVersion7(), At), ct);

        const string Sql = "SELECT Value = ErasedUnder FROM bff.Orders WHERE OrderId = {0}";
        (await fixture.ScalarAsync<string>(Sql, order)).ShouldBe($"[\"{request}\"]");
        (await fixture.ScalarAsync<string>(Sql, bystandersOrder)).ShouldBe("[]");
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task An_order_placed_after_the_erasure_is_kept_by_whichever_event_arrives(string name)
    {
        Guid order = Guid.CreateVersion7();
        Guid request = await RecordErasureAsync(_subject, At.AddDays(-1));

        await ApplyAsync(name, order, _subject, [request]);

        (await fixture.OrderAsync(order)).ShouldNotBeNull().CustomerId.ShouldBe(_subject);
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task An_order_placed_after_one_erasure_is_deleted_by_a_later_one(string name)
    {
        Guid order = Guid.CreateVersion7();
        Guid earlier = await RecordErasureAsync(_subject, At.AddDays(-2));
        await RecordErasureAsync(_subject, At.AddDays(-1));

        await ApplyAsync(name, order, _subject, [earlier]);

        (await fixture.OrderAsync(order)).ShouldBeNull("the second request names the order the first did not");
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task An_event_carrying_the_empty_customer_erases_the_order_whoever_the_row_names(string name)
    {
        // Ordering publishes it after anonymising the order (ADR-098), and no erasure here ever names that customer.
        Guid order = Guid.CreateVersion7();
        Guid unseen = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();
        await ApplyAsync("Placed", order, _subject);
        await ApplyAsync("Placed", bystandersOrder, _bystander);

        await ApplyAsync(name, order, Guid.Empty);
        await ApplyAsync(name, unseen, Guid.Empty);
        await ApplyAsync("Dispatched", order, _subject);
        await ApplyAsync("Dispatched", unseen, _subject);

        (await fixture.OrderAsync(order)).ShouldBeNull("the row went, and no later event brings it back");
        (await fixture.LinesAsync(order)).ShouldBeEmpty();
        (await fixture.OrderAsync(unseen)).ShouldBeNull("an order nobody owns is one no customer can read");
        (await fixture.OrderAsync(bystandersOrder)).ShouldNotBeNull().CustomerId.ShouldBe(_bystander);
    }

    [Fact]
    public async Task An_erasure_committing_between_the_write_and_the_check_still_ends_with_no_row()
    {
        Guid order = Guid.CreateVersion7();
        ErasureBetweenWriteAndCheck between = new(fixture, order, _subject, new SqlErasedSubjects(Connections()));
        OrderProjection projection = new(
            Connections(),
            between,
            TimeProvider.System,
            NullLogger<OrderProjection>.Instance);

        await projection.HandleAsync(OrderEvents.Placed(order, _subject, At), TestContext.Current.CancellationToken);

        between.RowWasThereWhenAsked.ShouldBeTrue("the check has to come after the write, or this proves nothing");
        (await fixture.OrderAsync(order)).ShouldBeNull();
        (await fixture.LinesAsync(order)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Dispatched")]
    [InlineData("Delivered")]
    [InlineData("Authorised")]
    [InlineData("Refunded")]
    [InlineData("Amended")]
    [InlineData("Packed")]
    [InlineData("Proposed")]
    [InlineData("ProposalAccepted")]
    [InlineData("ProposalClosed")]
    [InlineData("ReceiptIssued")]
    [InlineData("PriceHoldExtended")]
    [InlineData("PriceProposed")]
    [InlineData("PriceProposalClosed")]
    [InlineData("Repriced")]
    public async Task A_replayed_event_that_names_no_customer_does_not_revive_an_erased_order(string name)
    {
        Guid order = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();
        await RecordErasureAsync(_subject, At.AddDays(-1));
        await ApplyAsync("Placed", order, _subject);
        await ApplyAsync("Placed", bystandersOrder, _bystander);

        await ApplyAsync(name, order, _subject);
        await ApplyAsync(name, bystandersOrder, _bystander);

        (await fixture.OrderAsync(order)).ShouldBeNull("the order was erased, and the event names no one to ask about");
        (await fixture.OrderAsync(bystandersOrder)).ShouldNotBeNull().CustomerId.ShouldBe(_bystander);
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task A_request_closed_beyond_the_margin_before_the_event_is_not_asked(string name)
    {
        Guid order = Guid.CreateVersion7();
        await RecordErasureAsync(_subject, At.AddDays(-30), PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));

        await ApplyAsync(name, order, _subject);

        (await fixture.OrderAsync(order)).ShouldNotBeNull("the owner anonymised before the event was sourced");
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task A_request_closed_inside_the_margin_before_the_event_is_still_asked(string name)
    {
        Guid order = Guid.CreateVersion7();
        await RecordErasureAsync(_subject, At.AddDays(-30), PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        await ApplyAsync(name, order, _subject);

        (await fixture.OrderAsync(order)).ShouldBeNull("the clocks may disagree by the margin, so the row counts");
    }

    [Fact]
    public async Task An_event_that_names_no_customer_is_kept_for_an_order_nobody_erased()
    {
        Guid order = Guid.CreateVersion7();
        await RecordErasureAsync(_subject, At.AddDays(-1));

        await ApplyAsync("Dispatched", order, _bystander);

        (await fixture.OrderAsync(order)).ShouldNotBeNull().TrackingNumber.ShouldBe(OrderEvents.TrackingNumber);
    }

    [Fact]
    public async Task An_event_that_names_no_customer_arriving_first_is_dropped_once_the_customer_is_found_erased()
    {
        Guid order = Guid.CreateVersion7();
        await RecordErasureAsync(_subject, At.AddDays(-1));

        await ApplyAsync("Dispatched", order, _subject);
        (await fixture.OrderAsync(order)).ShouldNotBeNull("nothing yet says whose order this is");

        await ApplyAsync("Placed", order, _subject);
        await ApplyAsync("Dispatched", order, _subject);

        (await fixture.OrderAsync(order)).ShouldBeNull("the placing found the customer erased and took the row");
    }

    private IDbConnectionFactory Connections() => fixture.Factory.Services.GetRequiredService<IDbConnectionFactory>();

    /// <summary>Closed <paramref name="closedBefore"/> before the events' time when given; EF raw SQL cannot take
    /// a null, so an open row is the form without the column.</summary>
    private static async Task<Guid> RecordErasureAsync(
        BffServiceFixture fixture,
        Guid subject,
        DateTimeOffset erasedAt,
        TimeSpan? closedBefore = null)
    {
        Guid request = Guid.CreateVersion7();
        string hash = PersonalDataErasure.HashSubject(request, subject);

        if (closedBefore is { } before)
        {
            await fixture.ExecuteAsync(
                """
                INSERT INTO bff.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt, ClosedAt)
                VALUES ({0}, {1}, 0, {2}, {3})
                """,
                request,
                hash,
                erasedAt,
                At - before);

            return request;
        }

        await fixture.ExecuteAsync(
            "INSERT INTO bff.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt) VALUES ({0}, {1}, 0, {2})",
            request,
            hash,
            erasedAt);

        return request;
    }

    private Task<Guid> RecordErasureAsync(Guid subject, DateTimeOffset erasedAt, TimeSpan? closedBefore = null) =>
        RecordErasureAsync(fixture, subject, erasedAt, closedBefore);

    private async Task ApplyAsync(
        string name,
        Guid order,
        Guid customer,
        IReadOnlyList<Guid>? erasedUnder = null)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        CancellationToken ct = TestContext.Current.CancellationToken;

        switch (name)
        {
            case "Placed":
                await Handler<OrderPlaced>(services)
                    .HandleAsync(OrderEvents.Placed(order, customer, At, erasedUnder), ct);
                break;
            case "Confirmed":
                await Handler<OrderConfirmed>(services)
                    .HandleAsync(OrderEvents.Confirmed(order, customer, At, erasedUnder: erasedUnder), ct);
                break;
            case "Dispatched":
                await Handler<ShipmentDispatched>(services).HandleAsync(OrderEvents.Dispatched(order, At), ct);
                break;
            case "Delivered":
                await Handler<ShipmentDelivered>(services).HandleAsync(OrderEvents.Delivered(order, At), ct);
                break;
            case "ReceiptIssued":
                await Handler<ReceiptIssued>(services).HandleAsync(OrderEvents.ReceiptIssued(order, At), ct);
                break;
            case "Authorised":
                await Handler<PaymentAuthorised>(services).HandleAsync(OrderEvents.Authorised(order, At), ct);
                break;
            case "Refunded":
                await Handler<PaymentRefunded>(services).HandleAsync(OrderEvents.Refunded(order, At), ct);
                break;
            case "Amended":
                await Handler<OrderAmended>(services).HandleAsync(OrderEvents.Amended(order, At), ct);
                break;
            case "Packed":
                await Handler<OrderPacked>(services).HandleAsync(OrderEvents.Packed(order, At), ct);
                break;
            case "Proposed":
                await Handler<OrderAmendmentProposed>(services)
                    .HandleAsync(OrderEvents.Proposed(order, Guid.CreateVersion7(), At), ct);
                break;
            case "ProposalAccepted":
                await Handler<OrderAmendmentAccepted>(services)
                    .HandleAsync(OrderEvents.ProposalAccepted(order, Guid.CreateVersion7(), At), ct);
                break;
            case "ProposalClosed":
                await Handler<OrderAmendmentClosed>(services)
                    .HandleAsync(OrderEvents.ProposalClosed(order, Guid.CreateVersion7(), At), ct);
                break;
            case "PriceHoldExtended":
                await Handler<OrderPriceHoldExtended>(services)
                    .HandleAsync(OrderEvents.PriceHoldExtended(order, At, At.AddMinutes(20)), ct);
                break;
            case "PriceProposed":
                await Handler<OrderPriceProposed>(services).HandleAsync(OrderEvents.PriceProposed(order, At), ct);
                break;
            case "PriceProposalClosed":
                await Handler<OrderPriceProposalClosed>(services)
                    .HandleAsync(OrderEvents.PriceProposalClosed(order, At), ct);
                break;
            case "Repriced":
                await Handler<OrderRepriced>(services).HandleAsync(OrderEvents.Repriced(order, At), ct);
                break;
            default:
                await Handler<OrderCancelled>(services)
                    .HandleAsync(
                        OrderEvents.Cancelled(
                            order,
                            customer,
                            At,
                            CancelReasons.OutOfStock,
                            CancelOrigins.Workflow,
                            erasedUnder),
                        ct);
                break;
        }
    }

    private static IIntegrationEventHandler<T> Handler<T>(IServiceProvider services)
        where T : class =>
        services.GetServices<IIntegrationEventHandler<T>>().Single(h => h is OrderProjection);

    /// <summary>The audit row lands once the projection's write has committed and before it asks, as a racing
    /// erasure's.</summary>
    private sealed class ErasureBetweenWriteAndCheck(
        BffServiceFixture fixture,
        Guid order,
        Guid subject,
        IErasedSubjects real) : IErasedSubjects
    {
        public bool RowWasThereWhenAsked { get; private set; }

        public async Task<bool> IsErasedAsync(
            Guid subjectId,
            IReadOnlyCollection<Guid> placedAfter,
            DateTimeOffset sourcedAt,
            CancellationToken ct)
        {
            RowWasThereWhenAsked = await fixture.OrderAsync(order) is not null;
            await RecordErasureAsync(fixture, subject, At);

            return await real.IsErasedAsync(subjectId, placedAfter, sourcedAt, ct);
        }
    }
}
