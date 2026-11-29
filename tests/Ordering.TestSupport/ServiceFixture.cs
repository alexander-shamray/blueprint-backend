using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.Migrator;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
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
    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Ordering",
            MigratorHost.Build,
            (services, ct) => services.GetRequiredService<MigrationRunner>().RunAsync(ct),
            migratorConnectionString,
            runtimeConnectionString);

    /// <summary>Messages a queue holds, read from the broker, or zero when the queue does not exist yet.</summary>
    public async Task<int> QueueDepthAsync(string queue)
    {
        foreach (string[] columns in await BrokerRowsAsync(["list_queues", "name", "messages"]))
        {
            if (columns.Length == 2 && columns[0] == queue)
                return int.Parse(columns[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        return 0;
    }

    /// <summary>The queues an exchange routes to, through each exchange bound below it, read from the broker.</summary>
    public async Task<string[]> QueuesReachedFromAsync(string exchange)
    {
        IReadOnlyList<string[]> bindings =
            await BrokerRowsAsync(["list_bindings", "source_name", "destination_name", "destination_kind"]);
        HashSet<string> visited = new(StringComparer.Ordinal) { exchange };
        Queue<string> pending = new([exchange]);
        SortedSet<string> queues = new(StringComparer.Ordinal);

        while (pending.TryDequeue(out string? source))
        {
            foreach (string[] binding in bindings.Where(columns => columns.Length == 3 && columns[0] == source))
            {
                if (binding[2] == "queue")
                    queues.Add(binding[1]);
                else if (visited.Add(binding[1]))
                    pending.Enqueue(binding[1]);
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
            [(ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
            "EUR",
            [],
            DateTimeOffset.UtcNow);
        order.ClearDomainEvents();

        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order.Id.Value;
    }
}
