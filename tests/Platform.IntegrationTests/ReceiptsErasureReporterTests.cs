using Common.Contracts.Privacy.V1;
using Receipts.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Platform.IntegrationTests;

/// <summary>What Receipts tells Privacy, and where, which the endpoint test cannot read back off the queue.</summary>
public class ReceiptsErasureReporterTests
{
    private static readonly Guid Request = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task The_completion_names_receipts_and_the_request_and_goes_to_privacys_exchange()
    {
        HeldSends sends = new();
        ErasureReporter reporter = new(sends);

        await reporter.ReportAsync(Request, 3, TestContext.Current.CancellationToken);

        (Uri address, object message) = sends.Pending.ShouldHaveSingleItem();
        address.ShouldBe(new Uri("exchange:privacy-completions"));
        message.ShouldBe(new PersonalDataDeleteCompleted(Request, "receipts", 3));
    }
}
