// Removed with: Ordering
using Shouldly;
using Web.Bff.Observability;
using Xunit;

namespace Web.Bff.Tests;

public sealed partial class MetricsRegistrationTests
{
    [Fact]
    public void The_projections_gauge_is_registered_and_forced()
    {
        Registered().ShouldContain(typeof(ProjectionMetrics));
        Initialisers().ShouldContain(typeof(ProjectionMetricsInitialiser));
    }
}
