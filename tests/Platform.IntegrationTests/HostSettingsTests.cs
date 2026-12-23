using Shouldly;
using Xunit;

namespace Platform.IntegrationTests;

public class HostSettingsTests
{
    [Fact]
    public void No_referenced_hosts_settings_reach_the_directory_a_tests_own_server_reads()
    {
        File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .ShouldBeFalse("A server a test starts would bind the ports a referenced host's file names.");
    }
}
