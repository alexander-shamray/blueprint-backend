using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-241's log and its lookup against a real engine: the key and the collation are the rule.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class NotificationLogTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_row_is_read_back_by_channel_and_event()
    {
        await AddAsync(Row("default", "evt_1"));

        (await HoldsAsync("default", "evt_1")).ShouldBeTrue();
        (await HoldsAsync("default", "evt_2")).ShouldBeFalse();
        (await HoldsAsync("other", "evt_1")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_row_for_one_event_violates_the_key()
    {
        await AddAsync(Row("default", "evt_1"));

        await Should.ThrowAsync<DbUpdateException>(() => AddAsync(Row("default", "evt_1")));
    }

    [Fact]
    public async Task An_event_id_is_matched_by_case()
    {
        // Two ids that differ by case are two events: the provider's id is opaque.
        await AddAsync(Row("default", "evt_a"));
        await AddAsync(Row("default", "EVT_A"));

        (await HoldsAsync("default", "Evt_A")).ShouldBeFalse();
    }

    [Fact]
    public async Task An_intent_is_found_by_channel_and_reference()
    {
        OrderId order = await SeedIntentAsync("default", "psp_found");

        (await FindAsync("default", "psp_found")).ShouldBe(PaymentIntentId.First(order));
        (await FindAsync("default", "psp_missing")).ShouldBeNull();
    }

    [Fact]
    public async Task A_reference_under_another_channel_is_not_found()
    {
        await SeedIntentAsync("default", "psp_theirs");

        (await FindAsync("second", "psp_theirs")).ShouldBeNull();
    }

    [Fact]
    public async Task A_reference_two_intents_hold_names_neither()
    {
        await SeedIntentAsync("default", "psp_twice");
        await SeedIntentAsync("default", "psp_twice");

        (await FindAsync("default", "psp_twice")).ShouldBeNull();
    }

    private static PaymentNotification Row(string channel, string eventId) =>
        new(
            channel,
            eventId,
            OrderId.New(),
            "psp_1",
            ProviderNotification.Authorised,
            42.10m,
            "EUR",
            Now,
            Now,
            NotificationOutcomes.Applied);

    private async Task AddAsync(PaymentNotification row)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        scope.ServiceProvider.GetRequiredService<IPaymentNotificationLog>().Add(row);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<bool> HoldsAsync(string channel, string eventId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentNotificationLog>()
            .HoldsAsync(channel, eventId, Ct);
    }

    private async Task<PaymentIntentId?> FindAsync(string channel, string reference)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentIntentRepository>()
            .FindAsync(channel, reference, Ct);
    }

    private async Task<OrderId> SeedIntentAsync(string channel, string reference)
    {
        OrderId order = OrderId.New();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        db.Add(PaymentIntent.Authorised(PaymentIntentId.First(order), 42.10m, "EUR", channel, reference, Now));
        await db.SaveChangesAsync(Ct);

        return order;
    }
}
