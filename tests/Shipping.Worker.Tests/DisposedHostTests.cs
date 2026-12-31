using System.Runtime.CompilerServices;
using Common.TestSupport;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Shipping.Application.Addresses;
using Shipping.Domain.Shipments;
using Shipping.TestSupport;
using Shouldly;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>A disposed host is collected, though the address source it dialled never answered.</summary>
public sealed class DisposedHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_disposed_host_whose_address_source_never_answered_is_collected()
    {
        WeakReference host = await DisposedAsync();

        (await DisposedHost.IsCollectedAsync(host, Ct)).ShouldBeTrue("the channel goes on dialling and holds the host");
    }

    // A method of its own and not inlined, so no local of the test's holds the factory.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> DisposedAsync()
    {
        // A connection pool of its own: a failed open starts a timer that holds the host, for five seconds at first and
        // for up to a minute in a pool that has failed before.
        const string sql = Unreachable.Sql + ";Application Name=" + nameof(DisposedHostTests);
        await using ShippingWorkerFactory factory = new(sql, Unreachable.Rabbit);
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();

        await Should.ThrowAsync<RpcException>(() =>
            scope.ServiceProvider
                .GetRequiredService<IDeliveryAddressSource>()
                .GetAsync(new OrderId(Guid.CreateVersion7()), Ct));

        return new WeakReference(factory);
    }
}
