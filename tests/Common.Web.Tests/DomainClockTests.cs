using System.Diagnostics;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>§5.4's rule that the domain never reads the clock, as the build of a Domain project holds it.</summary>
public sealed class DomainClockTests
{
    private const string Analyser = "Microsoft.CodeAnalysis.BannedApiAnalyzers";
    private const string BannedList = "BannedSymbols.txt";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_domain_project_has_the_analyser_and_the_list()
    {
        string[] projects =
        [
            .. Directory
                .EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
                .Where(path => Path.GetFileNameWithoutExtension(path).EndsWith("Domain", StringComparison.Ordinal))
        ];
        string[] names = [.. projects.Select(path => Path.GetFileNameWithoutExtension(path))];
        names.ShouldContain("Common.Domain");
        // Read from the tree, so a fork that removes any service still passes, and a service the walk misses does not.
        string[] services =
        [
            .. Directory
                .EnumerateDirectories(
                    Path.Combine(RepositoryRoot(), "src", "Services"),
                    "*.Domain",
                    SearchOption.AllDirectories)
                .Select(path => Path.GetFileName(path))
        ];
        services.ShouldBeSubsetOf(names);

        ParallelOptions few = new() { MaxDegreeOfParallelism = 4, CancellationToken = Ct };
        await Parallel.ForEachAsync(
            projects,
            few,
            async (project, _) =>
            {
                (int exit, string output) = await RunAsync(
                    ["msbuild", project, "-getItem:PackageReference", "-getItem:AdditionalFiles"]);

                exit.ShouldBe(0, output);
                using JsonDocument evaluated = JsonDocument.Parse(output);
                JsonElement items = evaluated.RootElement.GetProperty("Items");
                JsonElement analyser = items
                    .GetProperty("PackageReference")
                    .EnumerateArray()
                    .Where(item => item.GetProperty("Identity").GetString() == Analyser)
                    .ShouldHaveSingleItem(project);
                analyser.GetProperty("PrivateAssets").GetString().ShouldBe("all", project);
                string list = items
                    .GetProperty("AdditionalFiles")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("FullPath").GetString().ShouldNotBeNull())
                    .Where(path => Path.GetFileName(path) == BannedList)
                    .ShouldHaveSingleItem(project);
                File.Exists(list).ShouldBeTrue(list);
            });
    }

    [Fact]
    public async Task A_new_domain_project_that_reads_the_clock_fails_its_build_at_each_reading()
    {
        string[] readings =
        [
            "DateTime.Now",
            "DateTime.UtcNow",
            "DateTimeOffset.Now",
            "DateTimeOffset.UtcNow",
            "TimeProvider.System"
        ];
        // Under the root's artifacts/, so it takes the shared build files as a project under src/ does.
        DirectoryInfo directory = Directory.CreateDirectory(
            Path.Combine(RepositoryRoot(), "artifacts", $"domain-clock-{Guid.NewGuid():N}", "Brand.New.Domain"));
        try
        {
            string project = Path.Combine(directory.FullName, "Brand.New.Domain.csproj");
            await File.WriteAllTextAsync(project, """<Project Sdk="Microsoft.NET.Sdk" />""", Ct);
            await File.WriteAllLinesAsync(
                Path.Combine(directory.FullName, "Clock.cs"),
                [
                    "namespace Brand.New.Domain;",
                    "public static class Clock",
                    "{",
                    .. readings.Select((reading, at) => $"    public static object Read{at}() => {reading};"),
                    "}"
                ],
                Ct);

            (int exit, string output) = await RunAsync(
                ["build", project, $"-p:ArtifactsPath={Path.Combine(directory.FullName, "out")}"]);

            exit.ShouldNotBe(0, output);
            foreach (string reading in readings)
                output.ShouldContain($"error RS0030: The symbol '{reading}' is banned");
            output.ShouldContain("section 5.4");
        }
        finally
        {
            directory.Parent!.Delete(recursive: true);
        }
    }

    private static async Task<(int Exit, string Output)> RunAsync(string[] arguments)
    {
        ProcessStartInfo start = new("dotnet", arguments)
        {
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // The messages are matched in English, and a build server left behind would hold the pipes open.
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["UseSharedCompilation"] = "false";

        using Process process = Process.Start(start).ShouldNotBeNull();
        Task<string> output = process.StandardOutput.ReadToEndAsync(Ct);
        Task<string> error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);

        return (process.ExitCode, await output + await error);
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
