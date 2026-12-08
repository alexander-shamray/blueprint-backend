using Common.Application;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application;
using Notifications.Infrastructure;
using Notifications.Infrastructure.Observability;

namespace Notifications.Api.Tests;

/// <summary>§13.6's registration rules, over the API's half of the service (ADR-118).</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<ApiMetricsInitialiser>
{
    /// <summary>No <c>MessagingMetrics</c>: this host has no bus.</summary>
    protected override IReadOnlyCollection<Type> SharedMetrics => [typeof(RequestMetrics)];

    protected override IReadOnlyCollection<Type> OwnMetrics => [];

    /// <summary>The registration helpers the API's <c>Program</c> calls, over unreachable configuration.</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Notifications"] = NotificationsApiFactory.UnreachableSql
                })
            .Build();

        ServiceCollection services = new();
        services.AddNotificationsApplication(NotificationsHost.Api);
        services.AddNotificationsInfrastructure(configuration, NotificationsHost.Api);

        return services;
    }
}
