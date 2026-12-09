using Microsoft.Extensions.DependencyInjection;
using Ordering.Domain.Orders;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>A line's quantity is stored to the thousandth and loaded as it was (ADR-282).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FractionalQuantityTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_fraction_is_loaded_as_stored_and_priced_by_the_one_line_amount()
    {
        Guid orderId = await fixture.SeedOrderAsync(Guid.CreateVersion7());
        await fixture.ExecuteAsync("UPDATE ordering.OrderLines SET Quantity = 1.255 WHERE OrderId = {0}", orderId);

        Order order = (await LoadAsync(orderId)).ShouldNotBeNull();

        order.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1.255m);
        // 19.99 x 1.255 = 25.08745, rounded half to even at the euro's two places (ADR-268).
        order.Total.Amount.ShouldBe(25.09m);
    }

    private async Task<Order?> LoadAsync(Guid orderId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(new OrderId(orderId), TestContext.Current.CancellationToken);
    }
}
