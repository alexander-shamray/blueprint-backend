// Removed with: Ordering
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

public sealed partial class TransportSecurityTests
{
    [Fact]
    public void The_scan_for_a_bus_reaches_an_operators_tool() =>
        BusProjects(RepositoryRoot())
            .ShouldContain(p => Path.GetFileName(p) == "bff-replay", "an operator's tool dials the broker too");
}
