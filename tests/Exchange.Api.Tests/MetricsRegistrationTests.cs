using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Exchange.Application;
using Exchange.Infrastructure;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.Infrastructure.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>.</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [typeof(OutboxMetrics), typeof(ImportMetrics), typeof(ExportMetrics), typeof(ExchangeMetrics)];

    /// <summary>Both registration helpers, over configuration that reaches nothing (§12.4).</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Exchange"] =
                        "Server=exchange-sql.invalid;Database=Exchange;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@exchange-rabbit.invalid:5672"
                })
            .Build();

        ServiceCollection services = new();
        services.AddExchangeApplication();
        services.AddExchangeInfrastructure(configuration);

        return services;
    }
}
