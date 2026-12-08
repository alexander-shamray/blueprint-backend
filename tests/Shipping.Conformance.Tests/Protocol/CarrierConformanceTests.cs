using Xunit;

namespace Shipping.Conformance.Tests.Protocol;

/// <summary>
/// ADR-275's conformance suite: every rule of <see cref="ProtocolChecks"/> asked of the carrier under test. This
/// namespace is what the image runs; the suite's own tests are beside it and stay out of the image (ADR-262).
/// </summary>
public sealed class CarrierConformanceTests(CarrierFixture fixture) : IClassFixture<CarrierFixture>
{
    public static TheoryData<string> Checks => [.. ProtocolChecks.All.Select(check => check.Name)];

    [Theory]
    [MemberData(nameof(Checks))]
    public Task The_carrier_holds(string check) =>
        ProtocolChecks.All.Single(c => c.Name == check).RunAsync(fixture.Target, TestContext.Current.CancellationToken);
}
