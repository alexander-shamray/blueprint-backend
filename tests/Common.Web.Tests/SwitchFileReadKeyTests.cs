using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>For a caller that keeps what a removed file said, where ADR-113's switch turns everything on.</summary>
public sealed class SwitchFileReadKeyTests : IDisposable
{
    private const string Read = "Hold:Read";

    private readonly string _directory = Directory.CreateTempSubdirectory("switch-read-").FullName;

    private string FilePath => Path.Combine(_directory, "hold.json");

    [Fact]
    public void A_caller_that_asks_is_told_whether_the_file_is_there()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddSwitchFile(FilePath, key => key == "Hold:Window", readKey: Read)
            .Build();
        using var built = configuration as IDisposable;
        configuration[Read].ShouldBeNull("no file has been read");

        File.WriteAllText(FilePath, """{ "Hold": { "Read": "no", "Other": "x" } }""");
        configuration.Reload();
        configuration[Read].ShouldBe(FilePath, "set by the source, whatever the file says");

        File.WriteAllText(FilePath, "{");
        configuration.Reload();
        configuration[Read].ShouldBe(FilePath, "a file that does not parse is still there");

        File.Delete(FilePath);
        configuration.Reload();
        configuration[Read].ShouldBeNull();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
