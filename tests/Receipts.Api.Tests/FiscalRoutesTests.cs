using Receipts.Domain.Documents;
using Receipts.Infrastructure.Fiscal;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-363's two maps: from a payment channel to a fiscal channel, and to a means code.</summary>
public sealed class FiscalRoutesTests
{
    private readonly FiscalRoutes _routes = new(
        new HashSet<string> { FiscalRoutes.Default, "cash-office" },
        new Dictionary<string, string> { ["cash"] = "cash-office", ["voucher"] = "cash-office" },
        new Dictionary<string, string> { ["card"] = "bank-card" });

    [Theory]
    [InlineData("cash", "cash-office")]
    [InlineData("card", FiscalRoutes.Default)]
    [InlineData(null, FiscalRoutes.Default)]
    public void A_payment_goes_where_its_channel_maps_and_otherwise_to_the_default(string? channel, string expected) =>
        _routes.For([Paid(channel)]).ShouldBe(expected);

    [Fact]
    public void Payments_whose_channels_map_to_one_fiscal_channel_go_there_together() =>
        _routes.For([Paid("cash"), Paid("voucher")]).ShouldBe("cash-office");

    [Theory]
    [InlineData("card")]
    [InlineData(null)]
    public void Payments_that_map_to_different_ones_go_to_neither(string? other) =>
        _routes.For([Paid("cash"), Paid(other)]).ShouldBeNull();

    [Theory]
    [InlineData("card", "bank-card")]
    [InlineData("cash", null)]
    [InlineData(null, null)]
    public void A_means_is_stated_only_where_it_is_mapped(string? channel, string? expected) =>
        _routes.MeansOf(channel).ShouldBe(expected);

    private static ReceiptPayment Paid(string? channel) => new("pay-1", 45m, channel);
}
