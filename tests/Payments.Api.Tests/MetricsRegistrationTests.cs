using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Payments.Api.Endpoints;
using Payments.Application;
using Payments.Application.Intents.CapturePayment;
using Payments.Infrastructure;
using Payments.Infrastructure.Observability;
using Payments.Infrastructure.Provider;

namespace Payments.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics), typeof(ProviderMetrics), typeof(CaptureMetrics), typeof(NotificationMetrics)];

    protected override IReadOnlyDictionary<Type, string> NotForced => new Dictionary<Type, string>
    {
        [typeof(NotificationMetrics)] =
            "the rate limiter builds NotificationRatePolicy, which takes it, as the host starts; " +
            "HostSmokeTests holds that"
    };

    /// <summary>All four registration helpers, over configuration that reaches nothing (§12.4).</summary>
    /// <remarks>With <c>AddPaymentChannels</c>, since <see cref="ProviderMetrics"/> is registered there.</remarks>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Payments"] =
                        "Server=payments-sql.invalid;Database=Payments;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@payments-rabbit.invalid:5672",
                    // Both read eagerly by AddPaymentChannels; HTTPS because the environment below is not Development.
                    ["Payments:DefaultChannel"] = "default",
                    ["Payments:Channels:default:BaseUrl"] = "https://payments-provider.invalid",
                    ["Payments:Channels:default:ApiKey"] = "not-a-real-key"
                })
            .Build();

        ServiceCollection services = new();
        services.AddPaymentsApplication(PaymentsHost.Api);
        services.AddPaymentsInfrastructure(configuration, PaymentsHost.Api);
        services.AddPaymentChannels(configuration, new TestEnvironment());
        services.AddNotificationIngress();

        return services;
    }

    /// <summary>Production rather than Development, the stricter branch a registration defect is found under.</summary>
    private sealed class TestEnvironment : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Payments.Api.Tests";

        public string EnvironmentName { get; set; } = Environments.Production;

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
