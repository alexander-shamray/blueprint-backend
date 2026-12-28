using Common.Contracts.Inventory.V2;
using Common.TestSupport;
using Inventory.Infrastructure.Messaging;
using Inventory.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>The exclusion faults a malformed message before <see cref="RetryPolicy.Standard"/>'s ladder.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetryExclusionTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_malformed_reserve_faults_exactly_once_without_climbing_the_retry_ladder()
    {
        IBus bus = fixture.Factory.Services.GetRequiredService<IBus>();
        var observer = new FaultCountingObserver();
        using ConnectHandle handle = bus.ConnectConsumeObserver(observer);

        var messageId = Guid.CreateVersion7();
        Task entered = observer.Entered(messageId);
        ISendEndpoint endpoint = await bus.GetSendEndpoint(
            new Uri($"queue:{DependencyInjection.CommandsQueue}"));
        await endpoint.Send(
            new ReserveStock(Guid.CreateVersion7(), [new StockLine(Guid.Empty, 1)]),
            c => c.MessageId = messageId,
            TestContext.Current.CancellationToken);

        // The deadline below opens at the attempt, not the send, which a loaded runner can leave queued.
        await Task.WhenAny(
            entered,
            Task.Delay(ReservationTestSupport.DeliveryBudget, TestContext.Current.CancellationToken));
        entered.IsCompletedSuccessfully.ShouldBeTrue(
            $"no consumer was entered for {messageId} within {ReservationTestSupport.DeliveryBudget}, " +
            "so the deadline below would be timing a delivery nothing has looked at");

        // Bounded by a deadline the whole ladder outlasts, so a message climbing it times out here, not a slow runner.
        await ReservationTestSupport.Eventually(
            () => Task.FromResult(observer.FaultsFor(messageId)),
            expected: 1,
            because: "Messaging/DependencyInjection.cs's r.Ignore<ContractMappingException>() faults it at once, " +
                "where RetryPolicy.Standard's ladder would still be climbing");

        // A message the broker delivered again at once would fault a second time within this wait.
        await Task.Delay(RetryPolicy.MinInterval + TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        observer.FaultsFor(messageId).ShouldBe(1, "the fault is the message's last");
    }
}
