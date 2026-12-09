using Xunit;

namespace Notifications.Conformance.Tests.Protocol;

/// <summary>
/// ADR-285's conformance suite: every rule of <see cref="ProtocolChecks"/> asked of the provider under test. This
/// namespace is what the image runs; the suite's own tests are beside it and stay out of the image (ADR-262).
/// </summary>
public sealed class ProviderConformanceTests(ProviderFixture fixture) : IClassFixture<ProviderFixture>
{
    public static TheoryData<string> Checks => [.. ProtocolChecks.All.Select(check => check.Name)];

    [Theory]
    [MemberData(nameof(Checks))]
    public Task The_provider_holds(string check) =>
        ProtocolChecks.All.Single(c => c.Name == check).RunAsync(fixture.Target, TestContext.Current.CancellationToken);
}
