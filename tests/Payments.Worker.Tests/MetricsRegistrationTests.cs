using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Payments.Application;
using Payments.Application.Intents.CapturePayment;
using Payments.Infrastructure;
using Payments.Infrastructure.Observability;
using Payments.Infrastructure.Provider;
using Payments.Infrastructure.Reconciliation;

namespace Payments.Worker.Tests;

/// <summary>§13.6's registration rules, over the worker's half of the service (ADR-250).</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<WorkerMetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(ProviderMetrics), typeof(CaptureMetrics), typeof(ReconciliationMetrics)];

    /// <summary>The registration helpers the worker's <c>Program</c> calls, over unreachable configuration.</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Payments"] = HostSmokeTests.UnreachableSql,
                    // Both read eagerly by AddPaymentChannels; HTTPS because the environment below is not Development.
                    ["Payments:DefaultChannel"] = "default",
                    ["Payments:Channels:default:BaseUrl"] = "https://payments-provider.invalid",
                    ["Payments:Channels:default:ApiKey"] = "not-a-real-key"
                })
            .Build();

        ServiceCollection services = new();
        services.AddPaymentsApplication(PaymentsHost.Worker);
        services.AddPaymentsInfrastructure(configuration, PaymentsHost.Worker);
        services.AddPaymentChannels(configuration, new TestEnvironment(), coverageCheck: false);

        return services;
    }

    /// <summary>Production rather than Development, the stricter branch a registration defect is found under.</summary>
    private sealed class TestEnvironment : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Payments.Worker.Tests";

        public string EnvironmentName { get; set; } = Environments.Production;

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
