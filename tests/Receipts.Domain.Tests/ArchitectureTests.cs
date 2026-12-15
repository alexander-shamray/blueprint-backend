using Receipts.Domain.Orders;
using Shouldly;
using Xunit;

namespace Receipts.Domain.Tests;

/// <summary>§4.2's first gate, by reflection, since the rule is about assembly references.</summary>
public class ArchitectureTests
{
    [Fact]
    public void Domain_references_only_common_domain_and_the_framework()
    {
        // An exact allow-list, as §4.2's table is: a System.* prefix would pass System.Data.SqlClient.
        string[] allowed = ["Common.Domain", "System.Collections", "System.Linq", "System.Runtime"];

        IEnumerable<string> referenced = typeof(OrderRecord).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name!);

        referenced.ShouldAllBe(name => allowed.Contains(name));
    }
}
