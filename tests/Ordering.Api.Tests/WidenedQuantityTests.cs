using Microsoft.Extensions.DependencyInjection;
using Ordering.Domain.Orders;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§7.4: the next release widens the line's quantity under this one, which goes on (ADR-282).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class WidenedQuantityTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await SetTypeAsync("decimal(19,3)");
    }

    public async ValueTask DisposeAsync()
    {
        // Emptied first, since the fraction below does not fit the column being restored.
        await fixture.ResetAsync();
        await SetTypeAsync("int");
    }

    [Fact]
    public async Task An_order_is_written_and_loaded_with_its_lines()
    {
        Guid orderId = await fixture.SeedOrderAsync(Guid.CreateVersion7());

        Order order = (await LoadAsync(orderId)).ShouldNotBeNull();

        order.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1);
        order.Total.Amount.ShouldBe(19.99m);
    }

    [Fact]
    public async Task A_fraction_is_thrown_on_rather_than_rounded()
    {
        Guid orderId = await fixture.SeedOrderAsync(Guid.CreateVersion7());
        await fixture.ExecuteAsync("UPDATE ordering.OrderLines SET Quantity = 1.25 WHERE OrderId = {0}", orderId);

        await Should.ThrowAsync<InvalidOperationException>(() => LoadAsync(orderId));
    }

    private async Task<Order?> LoadAsync(Guid orderId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(new OrderId(orderId), TestContext.Current.CancellationToken);
    }

    private Task SetTypeAsync(string type) =>
        fixture.ExecuteAsync($"ALTER TABLE ordering.OrderLines ALTER COLUMN Quantity {type} NOT NULL;");
}
