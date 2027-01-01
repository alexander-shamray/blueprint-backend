// Removed with: Ordering, Privacy
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using MessagingRegistration = Web.Bff.Messaging.DependencyInjection;

namespace Web.Bff.Tests;

// The orders an erasure takes, which go with the projection that holds them (ADR-456).
public sealed partial class BffErasureEndpointTests
{
    [Fact]
    public async Task The_narrow_account_binds_the_erasure_request_to_its_own_queue()
    {
        BusHealthStatus health = await fixture.Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, BffServiceFixture.StepDeadline);
        health.ShouldBe(BusHealthStatus.Healthy, "a refused exchange.bind closes the channel and the endpoint with it");

        (await fixture.BindingsAsync(MessagingRegistration.PrivacyQueue))
            .ShouldContain("Common.Contracts.Privacy.V1:PersonalDataDeleteRequested");
        (await fixture.BindingsAsync(MessagingRegistration.PrivacyQueue))
            .ShouldContain("Common.Contracts.Privacy.V1:PersonalDataDeleteClosed");
        (await fixture.BindingsAsync(MessagingRegistration.EventsQueue))
            .ShouldNotContain("Common.Contracts.Privacy.V1:PersonalDataDeleteRequested", "it has a queue of its own");
        (await fixture.BindingsAsync(MessagingRegistration.EventsQueue))
            .ShouldNotContain("Common.Contracts.Privacy.V1:PersonalDataDeleteClosed", "it has a queue of its own");
    }

    [Fact]
    public async Task The_subjects_orders_and_their_lines_go_and_a_bystanders_stay()
    {
        Guid subjectsOrder = Guid.CreateVersion7();
        Guid secondOrder = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();
        await SeedOrderAsync(subjectsOrder, Subject);
        await SeedOrderAsync(secondOrder, Subject);
        await SeedOrderAsync(bystandersOrder, Bystander);

        Guid request = Guid.CreateVersion7();
        await PublishRequestAsync(request);

        (await CountOrdersAsync(Subject)).ShouldBe(0);
        (await CountLinesAsync(subjectsOrder)).ShouldBe(0, "the lines go with their order, by the cascade");
        (await CountLinesAsync(secondOrder)).ShouldBe(0);
        (await CountOrdersAsync(Bystander)).ShouldBe(1);
        (await CountLinesAsync(bystandersOrder)).ShouldBe(1, "a bystander keeps their lines");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM bff.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(2, "each order is counted with what the request erased");
    }

    [Fact]
    public async Task An_order_no_event_has_named_a_customer_for_is_left_alone()
    {
        Guid unattributed = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.Orders (OrderId, FirstSeenAt, AsOf)
            VALUES ({0}, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET())
            """,
            unattributed);

        await PublishRequestAsync(Guid.CreateVersion7());

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM bff.Orders WHERE OrderId = {0}",
            unattributed)).ShouldBe(1, "a row with no owner is not the subject's, and the gauge counts it (ADR-051)");
    }

    [Fact]
    public async Task The_ids_of_the_deleted_orders_are_kept_and_a_bystanders_are_not()
    {
        Guid subjectsOrder = Guid.CreateVersion7();
        Guid secondOrder = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();
        await SeedOrderAsync(subjectsOrder, Subject);
        await SeedOrderAsync(secondOrder, Subject);
        await SeedOrderAsync(bystandersOrder, Bystander);

        await PublishRequestAsync(Guid.CreateVersion7());

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM bff.ErasedOrders WHERE OrderId IN ({0}, {1})",
            subjectsOrder,
            secondOrder)).ShouldBe(2, "a later event that names no customer is checked against these (ADR-098)");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM bff.ErasedOrders WHERE OrderId = {0}",
            bystandersOrder)).ShouldBe(0);
    }

    [Fact]
    public async Task A_failed_audit_write_rolls_the_orders_back_too()
    {
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);

        await ReportsOfAnErasureItsAuditRowRefusesAsync();

        (await CountOrdersAsync(Subject)).ShouldBe(1, "a step deletes in the request's own transaction");
    }

    private async Task SeedOrderAsync(Guid order, Guid customer)
    {
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.Orders (OrderId, CustomerId, FirstSeenAt, AsOf)
            VALUES ({0}, {1}, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET())
            """,
            order,
            customer);
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.OrderLines (OrderId, LineNumber, ProductId, Quantity, UnitPrice)
            VALUES ({0}, 1, {1}, 1, 9.99)
            """,
            order,
            Guid.CreateVersion7());
    }

    private Task<int> CountOrdersAsync(Guid customer) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.Orders WHERE CustomerId = {0}", customer);

    private Task<int> CountLinesAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.OrderLines WHERE OrderId = {0}", order);
}
