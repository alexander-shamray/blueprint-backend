using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>The operator switch file is layered last, so a key outside <c>Switches:Off</c> in it would win over the
/// Secret-sourced environment; only the switch reaches the configuration (ADR-187).</summary>
public sealed class OperatorSwitchFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("operator-switch-").FullName;

    private string FilePath => Path.Combine(_directory, "switches.json");

    [Fact]
    public void The_switch_names_bind_and_every_other_key_in_the_file_is_left_out()
    {
        File.WriteAllText(
            FilePath,
            """
            {
              "Switches": { "Off": [ "notifications-email" ] },
              "ConnectionStrings": { "Notifications": "Server=elsewhere" },
              "Authentication": { "Authority": "https://elsewhere" }
            }
            """);

        IConfigurationRoot configuration = Build();

        configuration["Switches:Off:0"].ShouldBe("notifications-email");
        configuration["ConnectionStrings:Notifications"].ShouldBe("Server=from-the-secret");
        configuration["Authentication:Authority"].ShouldBeNull();
    }

    [Fact]
    public void A_reload_that_brings_another_key_changes_only_the_switch()
    {
        File.WriteAllText(FilePath, """{ "Switches": { "Off": [ "a" ] } }""");
        IConfigurationRoot configuration = Build();

        File.WriteAllText(
            FilePath,
            """
            { "Switches": { "Off": [ "b" ] }, "ConnectionStrings": { "Notifications": "Server=elsewhere" } }
            """);
        configuration.Reload();

        configuration["Switches:Off:0"].ShouldBe("b");
        configuration["ConnectionStrings:Notifications"].ShouldBe("Server=from-the-secret");
    }

    /// <summary>A read during a reload, made here from the filter, the one step of a load a caller holds.</summary>
    [Fact]
    public void A_read_while_the_file_reloads_never_sees_a_key_it_leaves_out()
    {
        const string LeftOut = "ConnectionStrings:Elsewhere";
        File.WriteAllText(FilePath, $$"""{ "Switches": { "Off": [ "a" ] }, "{{LeftOut}}": "leaked" }""");
        IConfigurationRoot? root = null;
        List<string?> seen = [];
        root = new ConfigurationBuilder()
            .AddSwitchFile(
                FilePath,
                key =>
                {
                    if (root is not null)
                        seen.Add(root[LeftOut]);
                    return key != LeftOut;
                })
            .Build();

        root.Reload();

        seen.ShouldNotBeEmpty();
        seen.ShouldAllBe(value => value == null);
    }

    /// <summary>ADR-147's refusal reads a scalar at <c>Switches:Off</c>, so the filter must not be what hides
    /// one.</summary>
    [Fact]
    public void A_scalar_at_the_switch_still_reaches_the_configuration()
    {
        File.WriteAllText(FilePath, """{ "Switches": { "Off": "notifications-email" } }""");

        Build()["Switches:Off"].ShouldBe("notifications-email");
    }

    [Fact]
    public void A_key_that_only_shares_the_switch_prefix_is_left_out()
    {
        File.WriteAllText(FilePath, """{ "Switches": { "OffAlso": "x", "Other": "y" } }""");

        IConfigurationRoot configuration = Build();

        configuration["Switches:OffAlso"].ShouldBeNull();
        configuration["Switches:Other"].ShouldBeNull();
    }

    /// <summary>Two reloads, since the switches come back on at the second if the first emptied them.</summary>
    [Theory]
    [InlineData("""{ "Switches": { "Off": [ """)]
    [InlineData("")]
    [InlineData("[]")]
    public void A_reload_that_cannot_be_read_keeps_the_switches_last_read_and_says_so(string broken)
    {
        File.WriteAllText(FilePath, """{ "Switches": { "Off": [ "a", "b" ] } }""");
        IConfigurationRoot configuration = Build();

        File.WriteAllText(FilePath, broken);
        configuration.Reload();
        configuration.Reload();

        configuration["Switches:Off:0"].ShouldBe("a");
        configuration["Switches:Off:1"].ShouldBe("b");
        configuration[OperatorSwitchFile.UnreadKey].ShouldNotBeNull().ShouldContain(FilePath);
    }

    [Fact]
    public void A_file_that_arrives_broken_after_the_host_started_without_one_is_reported()
    {
        IConfigurationRoot configuration = Build();

        File.WriteAllText(FilePath, "{");
        configuration.Reload();

        configuration["Switches:Off:0"].ShouldBeNull();
        configuration[OperatorSwitchFile.UnreadKey].ShouldNotBeNull();
    }

    [Theory]
    [InlineData("""{ "Switches": { "Off": [ "b" ] } }""", "b")]
    [InlineData(null, null)]
    public void A_file_mended_or_removed_is_read_again_and_no_longer_reported(string? next, string? off)
    {
        File.WriteAllText(FilePath, """{ "Switches": { "Off": [ "a" ] } }""");
        IConfigurationRoot configuration = Build();
        File.WriteAllText(FilePath, "{");
        configuration.Reload();

        if (next is null)
            File.Delete(FilePath);
        else
            File.WriteAllText(FilePath, next);
        configuration.Reload();

        configuration["Switches:Off:0"].ShouldBe(off);
        configuration[OperatorSwitchFile.UnreadKey].ShouldBeNull();
    }

    /// <summary>Otherwise a stopped host goes on watching the directory, or the drive where it is absent.</summary>
    [Fact]
    public void The_directory_is_no_longer_watched_once_the_configuration_is_disposed()
    {
        IConfigurationRoot configuration = Build();
        IFileProvider files = configuration.Providers.OfType<FileConfigurationProvider>().Single()
            .Source.FileProvider.ShouldNotBeNull();

        ((IDisposable)configuration).Dispose();

        Should.Throw<ObjectDisposedException>(() => files.Watch("switches.json"));
    }

    [Fact]
    public void A_file_that_is_broken_at_the_first_read_still_refuses_the_host()
    {
        File.WriteAllText(FilePath, "{");

        Should.Throw<InvalidDataException>(Build);
    }

    [Fact]
    public void The_file_cannot_report_itself_unread()
    {
        File.WriteAllText(FilePath, """{ "Switches": { "Unread": "x" } }""");

        Build()[OperatorSwitchFile.UnreadKey].ShouldBeNull();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private IConfigurationRoot Build() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection([new("ConnectionStrings:Notifications", "Server=from-the-secret")])
            .AddOperatorSwitchFile(FilePath)
            .Build();
}
