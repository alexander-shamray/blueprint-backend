// Removed with: Privacy
using MassTransit;
using Xunit;

namespace Common.TestSupport;

public abstract partial class ServiceFixture<TFactory, TEntryPoint, TDbContext>
{
    /// <summary>Privacy's receive side of <c>privacy-completions</c>: its queue and its same-name exchange.</summary>
    /// <remarks>
    /// A holder sends to the exchange and binds nothing (ADR-190), so until Privacy has bound its queue a completion
    /// is dropped. This declares it as Privacy's own account, whose password is §14.1's local-development default.
    /// </remarks>
    public async Task DeclarePrivacyCompletionsAsync()
    {
        const string owner = "privacy";
        UriBuilder broker = new(BrokerConnectionString) { UserName = $"{owner}-svc", Password = $"local-dev-{owner}" };

        // A bus per attempt, since a start cancelled at the budget stops the bus it was starting.
        await DaemonRetry.RetryBoundedAsync(
            ct => Bus.Factory
                .CreateUsingRabbitMq(cfg =>
                {
                    cfg.Host(broker.Uri);
                    cfg.DeployTopologyOnly = true;
                    cfg.ReceiveEndpoint("privacy-completions", _ => { });
                })
                .DeployAsync(ct),
            BrokerCallBudget,
            DaemonRetry.Backoff,
            TestContext.Current.CancellationToken);
    }
}
