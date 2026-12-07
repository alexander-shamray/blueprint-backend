using Xunit;

namespace Payments.Conformance.Tests.Protocol;

/// <summary>
/// ADR-259's conformance suite: every rule of <see cref="ProtocolChecks"/> asked of the channel under test. This
/// namespace is what the image runs; the suite's own tests are beside it and stay out of the image (ADR-262).
/// </summary>
[Collection(nameof(ChannelCollection))]
public sealed class ChannelConformanceTests(ChannelFixture fixture)
{
    public static TheoryData<string> Checks => [.. ProtocolChecks.All.Select(check => check.Name)];

    [Theory]
    [MemberData(nameof(Checks))]
    public Task The_channel_holds(string check) =>
        ProtocolChecks.All.Single(c => c.Name == check).RunAsync(fixture.Target, TestContext.Current.CancellationToken);
}
