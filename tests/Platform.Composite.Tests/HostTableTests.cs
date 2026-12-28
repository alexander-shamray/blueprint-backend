using System.Text.RegularExpressions;
using System.Xml.Linq;
using Common.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>A host the solution has is a host the composite host runs (ADR-226).</summary>
/// <remarks>ADR-226's second form names its hosts in a table, a defaults file and a Compose file nothing else
/// reads, so a host added to the default form and forgotten here would leave this one short of it, unseen.
/// Each test names the missing piece and where it goes.</remarks>
public sealed partial class HostTableTests
{
    private const string CompositeProject = "Platform.Composite";

    private const string Table = "src/Composite/Platform.Composite/HostTable.cs";
    private const string Project = "src/Composite/Platform.Composite/Platform.Composite.csproj";
    private const string Defaults = "src/Composite/Platform.Composite/composite.json";
    private const string Compose = UnitConnections.ComposeFile;

    private const RegexOptions Lines = RegexOptions.Multiline;

    private static readonly string Root = RepositoryRoot();

    [Fact]
    public void Every_web_host_in_the_solution_is_a_row_of_the_table()
    {
        string[] rows = [.. HostTable.All.Select(AssemblyOf)];

        string[] missing = [.. WebHosts().Except(rows, StringComparer.Ordinal)];

        missing.ShouldBeEmpty(
            $"{string.Join(", ", missing)}: a web host in Platform.slnx that the composite host cannot run " +
            $"(ADR-226). Give it a ProjectReference with an alias of its own in {Project} and a row in {Table} " +
            $"under its Compose service's name, then its endpoints under Hosts in {Defaults} and its " +
            $"Hosts__{{name}}__ block in {Compose}, which the tests beside this one ask for.");
    }

    [Fact]
    public void Every_row_of_the_table_is_a_web_host_in_the_solution_named_once()
    {
        string[] hosts = [.. WebHosts()];

        string[] stale = [.. HostTable.All.Select(AssemblyOf).Except(hosts, StringComparer.Ordinal)];

        stale.ShouldBeEmpty(
            $"{string.Join(", ", stale)}: a row of {Table} whose project Platform.slnx no longer holds as a web " +
            $"host (ADR-226). Remove the row, its reference in {Project}, its subtree in {Defaults} and its block " +
            $"in {Compose}.");

        HostTable.All.Select(row => row.Key).ShouldBeUnique();
        HostTable.All.Select(AssemblyOf).ShouldBeUnique();
    }

    [Fact]
    public void One_host_named_without_an_index_is_refused_rather_than_run_as_all_of_them()
    {
        IConfiguration scalar = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Composite:Run", HostTable.All[0].Key)])
            .Build();

        Should.Throw<InvalidOperationException>(() => CompositeHost.Named(scalar))
            .Message.ShouldContain("Composite__Run__0");
    }

    [Fact]
    public void Every_row_is_named_for_a_service_a_compose_unit_declares()
    {
        string[] units =
        [
            .. Directory
                .EnumerateFiles(Path.Combine(Root, "deploy", "compose", "services"), "*.yml")
                .SelectMany(File.ReadLines)
                .Select(line => ComposeService().Match(line))
                .Where(match => match.Success)
                .Select(match => match.Groups["name"].Value)
        ];

        string[] unknown = [.. HostTable.All.Select(row => row.Key).Except(units, StringComparer.Ordinal)];

        unknown.ShouldBeEmpty(
            $"{string.Join(", ", unknown)}: a name in {Table} that no unit under deploy/compose/services declares. " +
            "A row carries its host's Compose service name, which is the name its subtree and its environment " +
            "prefix are read under (ADR-226, §14.1).");
    }

    [Fact]
    public void Every_row_listens_on_ports_of_its_own_in_the_defaults()
    {
        IConfiguration defaults = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, CompositeHost.DefaultsFile), optional: false)
            .Build();

        List<(string Host, int Port)> taken = [];
        foreach (string host in HostTable.All.Select(row => row.Key))
        {
            IConfiguration endpoints = CompositeHost.EndpointsOf(defaults, host);

            HealthProbe.PortOf(endpoints).ShouldNotBeNull(
                $"'{host}' has no HTTP/1.1 endpoint in the defaults, so the composite host refuses to build it " +
                $"(ADR-226). Add Hosts:{host}:Kestrel:Endpoints to {Defaults}, on a port no other host has, and " +
                "the addresses that follow from it: a gateway cluster's destination, a caller's hop.");

            // Its own appsettings.json's endpoints with the defaults over them: one the defaults left alone is
            // still the container's port, which a second host declares too.
            taken.AddRange(
                endpoints
                    .GetSection("Kestrel:Endpoints")
                    .GetChildren()
                    .Select(endpoint => (host, BindingAddress.Parse(endpoint["Url"]!).Port)));
        }

        string[] shared =
        [
            .. taken
                .GroupBy(entry => entry.Port)
                .Where(port => port.Count() > 1)
                .Select(port => $"{port.Key} ({string.Join(", ", port.Select(entry => entry.Host))})")
        ];

        shared.ShouldBeEmpty(
            $"{string.Join("; ", shared)}: a port two endpoints take in one process (ADR-226). Every endpoint a " +
            $"host's own appsettings.json declares needs a port of its own under Hosts:{{name}}:Kestrel:Endpoints " +
            $"in {Defaults}.");
    }

    [Fact]
    public void Every_row_has_its_environment_block_in_the_composite_compose_file()
    {
        string compose = File.ReadAllText(Path.Combine(Root, Compose));

        string[] missing =
        [
            .. HostTable.All
                .Select(row => row.Key)
                .Where(host => !Regex.IsMatch(compose, $@"^\s+Hosts__{Regex.Escape(host)}__\w+:", Lines))
        ];

        missing.ShouldBeEmpty(
            $"{string.Join(", ", missing)}: a host the `composite` service in {Compose} sets no key for " +
            "(ADR-226). Add its unit's environment there, each key under Hosts__{name}__, with the accounts " +
            "its unit under deploy/compose/services gives it (ADR-036).");
    }

    [Fact]
    public void Every_database_a_row_is_given_has_a_migrator_the_world_runs()
    {
        string[] missing =
        [
            .. UnitConnections
                .Read(Root)
                .Where(unit => unit.IsSql)
                .Select(unit => unit.Database())
                .Distinct()
                .Where(database => UnitConnections.MigratorOf(database) is null)
        ];

        missing.ShouldBeEmpty(
            $"{string.Join(", ", missing)}: a database {Compose} gives a row and CompositeWorld cannot " +
            "migrate, so no suite that boots every row would start (ADR-226). A rendered service's " +
            "{Name}.TestSupport project carries the job; give a host built by hand its own in " +
            "UnitConnections.MigratorOf.");
    }

    [Fact]
    public void Every_row_whose_host_ships_settings_carries_them_under_its_own_content_root()
    {
        Dictionary<string, string> directories = XDocument
            .Load(Path.Combine(Root, "Platform.slnx"))
            .Descendants("Project")
            .Select(project => project.Attribute("Path")!.Value)
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => Path.GetDirectoryName(path)!,
                StringComparer.Ordinal);
        string[] carried =
        [
            .. XDocument
                .Load(Path.Combine(Root, Project))
                .Descendants("HostSettings")
                .Select(item => item.Attribute("Host")!.Value)
        ];

        // CompositeHost falls back to the shared root for a host with no directory, so a missing line is silent.
        string[] missing =
        [
            .. HostTable.All
                .Where(row => File.Exists(Path.Combine(Root, directories[AssemblyOf(row)], "appsettings.json")))
                .Select(row => row.Key)
                .Except(carried, StringComparer.Ordinal)
        ];

        missing.ShouldBeEmpty(
            $"A host with an appsettings.json of its own and no HostSettings line in {Project} runs in the " +
            "composite host without it. Add the line, with Host set to the row's name.");
    }

    /// <summary>Every project under <c>src/</c> that the Web SDK builds, but for the composite host itself.</summary>
    /// <remarks>The SDK is what makes a project a host: a migrator is a job on the plain one (§15.2).</remarks>
    private static IEnumerable<string> WebHosts() =>
        XDocument
            .Load(Path.Combine(Root, "Platform.slnx"))
            .Descendants("Project")
            .Select(project => project.Attribute("Path")!.Value)
            .Where(path => path.StartsWith("src/", StringComparison.Ordinal))
            .Where(path => WebSdk().IsMatch(File.ReadAllText(Path.Combine(Root, path))))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => name != CompositeProject);

    private static string AssemblyOf(KeyValuePair<string, HostBuild> row) =>
        row.Value.Method.DeclaringType!.Assembly.GetName().Name!;

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex("""<Project\s+Sdk="Microsoft\.NET\.Sdk\.Web"\s*>""")]
    private static partial Regex WebSdk();

    [GeneratedRegex("^  (?<name>[a-z0-9-]+):\\s*$")]
    private static partial Regex ComposeService();
}
