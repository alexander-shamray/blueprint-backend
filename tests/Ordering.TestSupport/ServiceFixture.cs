using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.Migrator;
using Common.TestSupport;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Ordering.TestSupport;

/// <summary>Ordering's names, migrator, factory and seeded orders over the shared body (ADR-056).</summary>
/// <remarks>
/// It schedules, so its broker is §14.1's image with ADR-021's delayed exchange. Unsealed, so a suite that needs
/// the host configured otherwise can bring its own factory over its own containers.
/// </remarks>
public class ServiceFixture()
    : ServiceFixture<OrderingApiFactory, Program, OrderingDbContext>("Ordering", redis: true, schedules: true)
{
    /// <summary>A host of a test's own, the fixture's but for <paramref name="configure"/> and its bus.</summary>
    /// <remarks>
    /// <see cref="MassTransitHostedService"/> does not stop a bus that is still starting, so a host disposed early
    /// would go on consuming the fixture's queues.
    /// </remarks>
    public WebApplicationFactory<Program> DeriveHost(Action<IWebHostBuilder> configure) =>
        Factory.WithWebHostBuilder(builder =>
        {
            configure(builder);
            builder.ConfigureTestServices(services => services.Remove(services.Single(d =>
                d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType == typeof(MassTransitHostedService))));
        });

    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Ordering",
            MigratorHost.Build,
            (services, ct) => MigratorCommand.RunAsync(services, ct),
            migratorConnectionString,
            runtimeConnectionString);

    /// <summary>The queues an exchange routes to, through each exchange bound below it, read from the broker.</summary>
    public async Task<string[]> QueuesReachedFromAsync(string exchange)
    {
        IReadOnlyList<(string Source, string Destination, string Kind)> bindings = await BrokerBindingsAsync();
        HashSet<string> visited = new(StringComparer.Ordinal) { exchange };
        Queue<string> pending = new([exchange]);
        SortedSet<string> queues = new(StringComparer.Ordinal);

        while (pending.TryDequeue(out string? source))
        {
            foreach ((_, string destination, string kind) in bindings.Where(binding => binding.Source == source))
            {
                if (kind == "queue")
                    queues.Add(destination);
                else if (visited.Add(destination))
                    pending.Enqueue(destination);
            }
        }

        return [.. queues];
    }

    protected override Task<int> MigrateAsync(string connectionString) => RunMigratorAsync(connectionString);

    // Real Redis rather than the factory's unreachable default, because §8.5 claims a key per protected command.
    protected override OrderingApiFactory CreateFactory() =>
        new(ConnectionString, BrokerConnectionString, RedisCacheConnectionString, RedisCoordinationConnectionString);

    /// <summary>Widens <c>ordering-svc</c>'s write to publish the saga's inbound events (ADR-036).</summary>
    protected override string? HarnessWrite(string granted) =>
        "^(ordering-|inventory-commands$|payments-commands$|privacy-completions$|Common\\.Contracts|" +
        "Ordering\\.Infrastructure\\.Messaging:|MassTransit:)";

    /// <summary>
    /// Persists a real aggregate, so the row meets §5's invariants, with its events cleared so a seeded order
    /// stages no outbox row.
    /// </summary>
    public async Task<Guid> SeedOrderAsync(Guid customerId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        Order order = Order.Place(
            new CustomerId(customerId),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(19.99m, "EUR"), 0m)],
            "EUR",
            [],
            DateTimeOffset.UtcNow);
        order.ClearDomainEvents();

        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order.Id.Value;
    }
}
