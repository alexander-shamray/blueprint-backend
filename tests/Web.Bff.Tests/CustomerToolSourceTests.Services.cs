// Removed with the last of: Catalog, Inventory, Ordering
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

public sealed partial class CustomerToolSourceTests
{
    // Each source reads a service, so the empty platform has none until an adopter writes one.
    [Fact]
    public void The_host_has_a_source_for_the_other_cases_to_read() => Sources.ShouldNotBeEmpty();
}
