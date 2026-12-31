using StackExchange.Redis;

namespace Common.Infrastructure.Tests;

/// <summary>§8.1's grant as §14.1's Redis files ship it, provisioned under a test's own user and keys.</summary>
internal static class DocumentedRedisGrant
{
    /// <summary>From ADR-288's example, the one line no removed service takes; users.conf is held to it.</summary>
    public static IReadOnlyList<string> Rules() => RulesOf(OutsideServiceLine());

    /// <summary>The user of ADR-288's example of a service outside the platform.</summary>
    public static string OutsideServiceLine() =>
        File.ReadLines(PathOf("outside-service.conf")).Single(l => l.StartsWith("user ", StringComparison.Ordinal));

    /// <summary>Every user of the file both Compose instances load, the default one among them.</summary>
    public static IEnumerable<string> UserLines() =>
        File.ReadLines(PathOf("users.conf")).Where(l => l.StartsWith("user ", StringComparison.Ordinal));

    /// <summary>A file beside users.conf, such as ADR-288's example for a service outside the platform.</summary>
    public static string PathOf(string name) => Path.Combine(RepositoryRoot(), "deploy", "compose", "redis", name);

    /// <summary>What follows the key pattern: the command rules, without the name, switch or password.</summary>
    public static IReadOnlyList<string> RulesOf(string line)
    {
        string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int pattern = Array.FindIndex(tokens, t => t.StartsWith('~'));
        return pattern < 0
            ? throw new InvalidOperationException($"A users.conf line has no key pattern: {line}")
            : tokens[(pattern + 1)..];
    }

    public static async Task ProvisionAsync(IConnectionMultiplexer admin, string user, string password, string keys)
    {
        object[] grant = ["SETUSER", user, "reset", "on", $">{password}", $"~{keys}", .. Rules()];
        await admin.GetServer(admin.GetEndPoints()[0]).ExecuteAsync("ACL", grant);
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }
}
