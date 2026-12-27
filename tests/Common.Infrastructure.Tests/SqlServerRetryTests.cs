using System.Reflection;
using System.Text.RegularExpressions;
using Common.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary><see cref="SqlServerRetry"/>'s strategy, and every registration under src/ that must take it.</summary>
public sealed partial class SqlServerRetryTests
{
    [Theory]
    [InlineData(258, true)]    // A connect that timed out, as SqlClient numbers it on Linux.
    [InlineData(10060, true)]  // The same fault on Windows, which EF's own list holds.
    [InlineData(2627, false)]  // A duplicate key, so the probe can answer no.
    public void The_strategy_retries_a_connect_that_times_out(int number, bool retried)
    {
        using DbContext db = new(new DbContextOptionsBuilder()
            .UseSqlServer("Server=unused", sql => sql.EnableTransientRetry())
            .Options);
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();

        MethodInfo shouldRetryOn = strategy.GetType()
            .GetMethod("ShouldRetryOn", BindingFlags.Instance | BindingFlags.NonPublic)
            .ShouldNotBeNull();

        shouldRetryOn.Invoke(strategy, [SqlError(number)]).ShouldBe(retried);
    }

    [Fact]
    public void No_registration_under_src_calls_EF_Cores_own_retry()
    {
        string helper = Path.Combine("BuildingBlocks", "Common.Infrastructure", "Persistence", "SqlServerRetry.cs");

        Sources()
            .Where(file => !file.Path.EndsWith(helper, StringComparison.Ordinal))
            .Where(file => BareRetry().IsMatch(file.Code))
            .Select(file => file.Path)
            .ShouldBeEmpty();
    }

    [Fact]
    public void Every_registration_under_src_that_names_a_connection_takes_the_retry()
    {
        // An argument-less UseSqlServer() names no connection, so it configures no strategy of its own.
        (string Path, string Call)[] registrations =
        [
            .. Sources().SelectMany(file => SourceCode.Calls(file.Code, "UseSqlServer(")
                .Where(call => call != "UseSqlServer()")
                .Select(call => (file.Path, call))),
        ];

        registrations.ShouldContain(
            r => r.Path.EndsWith("BffPersistence.cs", StringComparison.Ordinal),
            "a scan missing a registration proves nothing of it");

        registrations
            .Where(r => !Retries().IsMatch(r.Call))
            .Select(r => r.Path)
            .ShouldBeEmpty();
    }

    [Fact]
    public void Every_migrators_forwarder_takes_the_retry()
    {
        (string Path, string Code)[] bridges =
            [.. Sources().Where(file => file.Path.EndsWith("MigratorCommand.cs", StringComparison.Ordinal))];

        bridges.ShouldContain(
            b => b.Path.Contains("Web.Bff.Persistence", StringComparison.Ordinal),
            "a scan missing a bridge proves nothing of it");

        // §4.2 keeps a migrator from naming the helper, so its host is only as good as this file.
        bridges
            .Where(b => !b.Code.Contains("sql.EnableTransientRetry()", StringComparison.Ordinal))
            .Select(b => b.Path)
            .ShouldBeEmpty();
    }

    private static IEnumerable<(string Path, string Code)> Sources()
    {
        string src = Path.Combine(RepositoryRoot(), "src");
        string separator = Path.DirectorySeparatorChar.ToString();

        return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal))
            .Select(file => (file, SourceCode.Code(File.ReadAllText(file))));
    }

    // SqlClient publishes no constructor for its exception, so the number is put there by reflection.
    private static SqlException SqlError(int number)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        object?[] arguments = [number, (byte)0, (byte)20, "server", "message", "procedure", 0, null, -1];
        ConstructorInfo constructor = typeof(SqlError).GetConstructors(Hidden)
            .Single(c => c.GetParameters().Length == arguments.Length
                && c.GetParameters()[^2].Name == "exception");
        SqlErrorCollection errors = (SqlErrorCollection)Activator.CreateInstance(
            typeof(SqlErrorCollection),
            nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", Hidden)!.Invoke(errors, [constructor.Invoke(arguments)]);

        return (SqlException)typeof(SqlException)
            .GetMethod(
                "CreateException",
                BindingFlags.Static | BindingFlags.NonPublic,
                [typeof(SqlErrorCollection), typeof(string)])!
            .Invoke(null, [errors, "17.0.0"])!;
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

    // A migrator takes it through its MigratorCommand (§4.2), every other registration directly.
    [GeneratedRegex(@"\.EnableTransientRetry\(\)|\bMigratorCommand\.EnableRetry\(sql\)")]
    private static partial Regex Retries();

    [GeneratedRegex(@"\bEnableRetryOnFailure\b")]
    private static partial Regex BareRetry();
}
