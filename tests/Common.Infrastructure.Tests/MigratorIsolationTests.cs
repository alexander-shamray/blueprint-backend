using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>ADR-185's check, held to the one runner and to every migrator under src/ that must go through it.</summary>
public sealed partial class MigratorIsolationTests
{
    [Fact]
    public void The_shared_runner_reads_the_isolation_before_it_migrates()
    {
        string runner = Path.Combine(
            RepositoryRoot(),
            "src",
            "BuildingBlocks",
            "Common.Infrastructure",
            "Migration",
            "MigrationRunner.cs");

        ChecksFirst(runner).ShouldBeTrue();
    }

    [Fact]
    public void Every_migrator_runs_the_shared_runner_and_migrates_nothing_itself()
    {
        string root = RepositoryRoot();
        string[] migrators =
            Directory.GetDirectories(Path.Combine(root, "src"), "*.Migrator", SearchOption.AllDirectories);

        migrators.ShouldContain(m => m.EndsWith("Web.Bff.Migrator"), "a scan missing a migrator proves nothing of it");

        // A Migrate call in a migrator's own source would apply DDL with no isolation read ahead of it.
        migrators
            .SelectMany(m => Directory.GetFiles(m, "*.cs", SearchOption.TopDirectoryOnly))
            .Where(file => Migration().IsMatch(SourceCode.WithoutComments(File.ReadAllText(file))))
            .Select(file => Path.GetRelativePath(root, file))
            .ShouldBeEmpty();

        migrators
            .Where(m => !RunsShared().IsMatch(
                SourceCode.WithoutComments(File.ReadAllText(Path.Combine(m, "Program.cs")))))
            .Select(m => Path.GetRelativePath(root, m))
            .ShouldBeEmpty();
    }

    [Fact]
    public void Every_MigratorCommand_resolves_the_shared_runner_and_migrates_nothing_itself()
    {
        string root = RepositoryRoot();
        string[] bridges =
            Directory.GetFiles(Path.Combine(root, "src"), "MigratorCommand.cs", SearchOption.AllDirectories);

        bridges.ShouldContain(b => b.Contains("Web.Bff.Persistence"), "a scan missing a bridge proves nothing of it");

        // Program.cs reaches the runner only through this file, so a bridge that migrated itself would skip the read.
        bridges
            .Where(file =>
            {
                string code = SourceCode.WithoutComments(File.ReadAllText(file));
                return !ResolvesShared().IsMatch(code) || Migration().IsMatch(code);
            })
            .Select(file => Path.GetRelativePath(root, file))
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("// if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "//     throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("/* if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal); */\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("await IsolationRefusalAsync(db, ct);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("var open = \"/*\"; await db.Database.MigrateAsync(ct); var close = \"*/\";\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("var sql = \"\"\"\n/*\n\"\"\"; await db.Database.MigrateAsync(ct); var tail = \"\"\"\n*/\n\"\"\";\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("var url = \"https://example.test\"; await db.Database.MigrateAsync(ct);\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("_ = db.Database.MigrateAsync(ct);\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("await db.Database.MigrateAsync(ct);\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);")]
    public void A_check_that_is_commented_out_discarded_or_late_does_not_count(string source) =>
        GuardsFirst(source).ShouldBeFalse();

    [Theory]
    [InlineData("var url = \"https://example.test\";\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("// .MigrateAsync( runs below\n"
        + "if (await IsolationRefusalAsync(db, ct) is { } refusal)\n"
        + "    throw new InvalidOperationException(refusal);\nawait db.Database.MigrateAsync(ct);")]
    [InlineData("if (await IsolationRefusalAsync(db, cancellationToken: ct).ConfigureAwait(false) "
        + "is { } refusal)\n{\n    throw new InvalidOperationException(refusal);\n}\ndb.Database.Migrate();")]
    public void A_guarded_check_ahead_of_the_migration_counts_whatever_a_comment_names(string source) =>
        GuardsFirst(source).ShouldBeTrue();

    [Theory]
    [InlineData("// return await MigratorCommand.RunAsync(scope.ServiceProvider, CancellationToken.None);", false)]
    [InlineData("return await MigratorCommand.RunAsync(scope.ServiceProvider, CancellationToken.None);", true)]
    public void A_migrator_runs_the_shared_runner_only_through_a_call_that_is_code(string source, bool runs) =>
        RunsShared().IsMatch(SourceCode.WithoutComments(source)).ShouldBe(runs);

    // Before, so a refused database is left as the operator made it, with no migration applied to it.
    private static bool ChecksFirst(string runner) => File.Exists(runner) && GuardsFirst(File.ReadAllText(runner));

    // Read without comments, so neither call counts for being named, and only the form that throws on a refusal
    // counts as the check.
    private static bool GuardsFirst(string source)
    {
        string code = SourceCode.WithoutComments(source);
        Match check = GuardedCheck().Match(code);
        Match migrate = Migration().Match(code);
        return check.Success && migrate.Success && migrate.Index > check.Index;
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

    [GeneratedRegex(
        @"^\s*if \(await IsolationRefusalAsync\([^()]*\)(?:\.ConfigureAwait\(false\))? "
            + @"is \{ \} (?<refusal>\w+)\)\s*\{?\s*throw new InvalidOperationException\(\k<refusal>\);",
        RegexOptions.Multiline)]
    private static partial Regex GuardedCheck();

    // Any spelling of a migration counts, so one ahead of the check is seen however it is written.
    [GeneratedRegex(@"\.Migrate(?:Async)?\(")]
    private static partial Regex Migration();

    [GeneratedRegex(@"\bMigratorCommand\.RunAsync\(")]
    private static partial Regex RunsShared();

    [GeneratedRegex(@"GetRequiredService<MigrationRunner<\w+>>\(\)\s*\.RunAsync\(")]
    private static partial Regex ResolvesShared();
}
