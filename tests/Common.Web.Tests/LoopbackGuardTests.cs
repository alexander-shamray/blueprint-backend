using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

public sealed class LoopbackGuardTests : IDisposable
{
    private const string AsksWindows = "Listens on every interface, which Windows' firewall asks about.";
    internal const string GuardArgument = "GUARD_RUN_ARGUMENT";

    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("loopback-guard-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static bool IsNotWindows => !OperatingSystem.IsWindows();

    public void Dispose() => _scratch.Delete(recursive: true);

    [Theory]
    [InlineData("InterNetwork:16:{0,80,0,0,0,0,0,0,0,0,0,0,0,0}", "0.0.0.0")]
    [InlineData("InterNetwork:16:{0,80,192,168,1,7,0,0,0,0,0,0,0,0}", "192.168.1.7")]
    [InlineData("InterNetworkV6:28:{0,80,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0}", "::")]
    [InlineData("SomethingNew:4:{0,80}", "SomethingNew:4:{0,80}")]
    [InlineData("InterNetwork:16:{0,80,127,0,0,1,0,0,0,0,0,0,0,0}", null)]
    [InlineData("InterNetworkV6:28:{0,80,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,0,0,0,0}", null)]
    public void Only_an_address_another_machine_reaches_is_named(string socketAddress, string? named)
    {
        LoopbackGuard.AddressBeyondLoopback(socketAddress).ShouldBe(named);
    }

    [Fact]
    public async Task A_run_that_listens_on_loopback_passes()
    {
        (int exit, string output) = await RunListeningAsync("--urls=http://127.0.0.1:0");

        exit.ShouldBe(0, output);
    }

    // Not on Windows, where the listener itself raises the prompt the guard is there to prevent.
    [Theory(Skip = AsksWindows, SkipUnless = nameof(IsNotWindows))]
    [InlineData("--urls=http://0.0.0.0:0", "0.0.0.0")]
    [InlineData("--urls=http://[::]:0", "::")]
    public async Task A_run_that_listens_on_every_interface_fails_and_names_the_address(string argument, string address)
    {
        (int exit, string output) = await RunListeningAsync(argument);

        exit.ShouldNotBe(0, output);
        output.ShouldContain($"listened on {address}, which is not loopback");
    }

    [Fact(Skip = AsksWindows, SkipUnless = nameof(IsNotWindows))]
    public async Task A_run_whose_configuration_file_names_every_interface_fails_and_names_the_address()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_scratch.FullName, "appsettings.json"),
            """{ "Kestrel": { "Endpoints": { "Rest": { "Url": "http://0.0.0.0:0" } } } }""",
            Ct);

        (int exit, string output) = await RunListeningAsync($"--contentRoot={_scratch.FullName}");

        exit.ShouldNotBe(0, output);
        output.ShouldContain("listened on 0.0.0.0, which is not loopback");
    }

    // The body of the runs above, in a process of its own; explicit, so no other run takes it.
    [Fact(Explicit = true)]
    public async Task A_host_listens_where_its_argument_says()
    {
        string argument = Environment.GetEnvironmentVariable(GuardArgument).ShouldNotBeNull();
        WebApplicationBuilder builder = WebApplication.CreateBuilder([argument]);
        builder.Logging.ClearProviders();
        await using WebApplication app = builder.Build();
        await app.StartAsync(Ct);

        // A round trip, as Kestrel's start returns before its first accept.
        string loopback = app.Urls.First().Contains("[::]", StringComparison.Ordinal) ? "[::1]" : "127.0.0.1";
        using HttpClient client = new();
        using HttpResponseMessage response =
            await client.GetAsync($"http://{loopback}:{new Uri(app.Urls.First()).Port}/", Ct);
    }

    [Fact]
    public async Task A_new_test_project_compiles_the_guards_without_asking_for_it()
    {
        // Under the root's artifacts/, so it takes the shared build files as a project under tests/ does.
        DirectoryInfo directory =
            Directory.CreateDirectory(Path.Combine(RepositoryRoot(), "artifacts", _scratch.Name, "Brand.New.Tests"));
        try
        {
            string project = Path.Combine(directory.FullName, "Brand.New.Tests.csproj");
            await File.WriteAllTextAsync(project, """<Project Sdk="Microsoft.NET.Sdk" />""", Ct);

            (int exit, string output) = await RunAsync(["msbuild", project, "-getItem:Compile"]);

            exit.ShouldBe(0, output);
            using JsonDocument items = JsonDocument.Parse(output);
            string?[] compiled =
            [
                .. items.RootElement
                    .GetProperty("Items")
                    .GetProperty("Compile")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("Filename").GetString())
            ];
            compiled.ShouldContain(nameof(LoopbackGuard));
            compiled.ShouldContain(nameof(ResolverGuard));
        }
        finally
        {
            directory.Parent!.Delete(recursive: true);
        }
    }

    [Fact]
    public void Every_project_that_runs_tests_has_the_name_the_shared_build_files_go_by()
    {
        string root = RepositoryRoot();
        string[] trees = ["src", "tests", "tools"];
        string[] running =
        [
            .. trees
                .SelectMany(tree => Directory.EnumerateFiles(
                    Path.Combine(root, tree),
                    "*.csproj",
                    SearchOption.AllDirectories))
                .Where(project => XDocument.Load(project)
                    .Descendants("PackageReference")
                    .Any(reference => (string?)reference.Attribute("Include") == "xunit.v3"))
                .Select(project => Path.GetFileNameWithoutExtension(project))
        ];

        running.ShouldContain("Common.Web.Tests");
        running
            .Where(name => !name.EndsWith("Tests", StringComparison.Ordinal))
            .ShouldBeEmpty("Directory.Build.props gives a project its guards by a name ending in Tests.");
    }

    private static Task<(int Exit, string Output)> RunListeningAsync(string argument) =>
        RunExplicitAsync(typeof(LoopbackGuardTests), nameof(A_host_listens_where_its_argument_says), argument);

    /// <summary>Runs one explicit test of this assembly in a process of its own, whose guards judge it alone.</summary>
    internal static Task<(int Exit, string Output)> RunExplicitAsync(Type suite, string method, string argument) =>
        RunAsync(
            [
                "test",
                "--test-modules",
                Path.GetRelativePath(RepositoryRoot(), typeof(LoopbackGuardTests).Assembly.Location),
                "--explicit",
                "only",
                "--filter-method",
                $"{suite.FullName}.{method}"
            ],
            argument);

    private static async Task<(int Exit, string Output)> RunAsync(string[] arguments, string? guardArgument = null)
    {
        ProcessStartInfo start = new("dotnet", arguments)
        {
            // global.json there gives `dotnet test` the runner CI has.
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment[GuardArgument] = guardArgument;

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
