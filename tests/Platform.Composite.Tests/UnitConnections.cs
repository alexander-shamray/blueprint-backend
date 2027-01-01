using System.Text.RegularExpressions;
using Common.Infrastructure.Redis;
using Common.Infrastructure.Transport;
using Common.TestSupport;
using Web.Bff.Migrator;
using Web.Bff.Persistence;

namespace Platform.Composite.Tests;

/// <summary>One connection the composite Compose file gives a host, under the name the host reads it by.</summary>
public sealed partial record UnitConnection(string Host, string Name, string Value)
{
    /// <summary>Whether it is a database's, which is every connection but the broker's and §8.1's two.</summary>
    public bool IsSql =>
        Name is not (TransportSecurity.BrokerConnection or RedisConnections.Cache or RedisConnections.Coordination);

    /// <summary>The database a SQL connection names.</summary>
    public string Database() => Named(Catalog(), "database");

    /// <summary>The service whose account a broker connection logs in under (ADR-036).</summary>
    public string BrokerService() => Named(Account(), "broker account");

    private string Named(Regex pattern, string what) =>
        pattern.Match(Value) is { Success: true } found
            ? found.Groups["name"].Value
            : throw new InvalidOperationException(
                $"Hosts__{Host}__ConnectionStrings__{Name} in {UnitConnections.ComposeFile} names no {what}.");

    [GeneratedRegex(@"\bDatabase=(?<name>\w+)")]
    private static partial Regex Catalog();

    [GeneratedRegex(@"^amqps?://(?<name>[a-z0-9-]+)-svc:")]
    private static partial Regex Account();
}

/// <summary>The connections ADR-226's Compose file gives its hosts, read from it and never listed again.</summary>
/// <remarks><see cref="CompositeWorld"/> points each at its own containers and runs each database's §7.4 job, so
/// a host ADR-232's render joins to that file is one the world boots with nothing written for it here.</remarks>
public static partial class UnitConnections
{
    public const string ComposeFile = "deploy/compose/docker-compose.composite.yml";

    private const string BffDatabase = "Bff";

    // A line that names a connection and is not read would start its host with none, so it is refused.
    private const string Marker = "__ConnectionStrings__";

    public static IReadOnlyList<UnitConnection> Read(string root) =>
    [
        .. File
            .ReadLines(Path.Combine(root, ComposeFile))
            .Where(line => line.Contains(Marker, StringComparison.Ordinal))
            .Select(line => Entry().Match(line) is { Success: true } entry
                ? entry
                : throw new InvalidOperationException(
                    $"{ComposeFile} gives a host a connection in a form the world does not read: {line.Trim()}"))
            .Select(entry => new UnitConnection(
                entry.Groups["host"].Value,
                entry.Groups["name"].Value,
                entry.Groups["value"].Value))
    ];

    /// <summary>The hosts the file gives §15.4's client credentials, which are those that call a peer.</summary>
    public static string[] Callers(string root) =>
    [
        .. File
            .ReadLines(Path.Combine(root, ComposeFile))
            .Select(line => Client().Match(line))
            .Where(client => client.Success)
            .Select(client => client.Groups["host"].Value)
    ];

    /// <summary>The §7.4 job of the service that owns <paramref name="database"/>, or null where none is
    /// found.</summary>
    /// <remarks>A service's is its test-support project's, found by the names §4.5's render gives every one,
    /// which the project file's reference to each such project brings here. The BFF's carries none.</remarks>
    public static Func<string?, string?, Task<int>>? MigratorOf(string database)
    {
        if (database == BffDatabase)
        {
            return (migrator, runtime) => MigratorRun.RunAsync(
                BffDatabase,
                MigratorHost.Build,
                (services, token) => MigratorCommand.RunAsync(services, token),
                migrator,
                runtime);
        }

        string support = $"{database}.TestSupport";

        return Type
            .GetType($"{support}.ServiceFixture, {support}", throwOnError: false)
            ?.GetMethod("RunMigratorAsync", [typeof(string), typeof(string)])
            ?.CreateDelegate<Func<string?, string?, Task<int>>>();
    }

    [GeneratedRegex("""^\s+Hosts__(?<host>[a-z0-9-]+)__ConnectionStrings__(?<name>\w+): "(?<value>.*)"\s*$""")]
    private static partial Regex Entry();

    [GeneratedRegex(@"^\s+Hosts__(?<host>[a-z0-9-]+)__Identity__Client__ClientId:")]
    private static partial Regex Client();
}
