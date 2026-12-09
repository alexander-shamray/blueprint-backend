using System.Globalization;
using Shouldly;
using Xunit;

namespace Common.Application.Tests;

/// <summary>A version 2 quantity in an integer store: kept when whole, refused when not (ADR-281).</summary>
public class WholeQuantityTests
{
    [Theory]
    [InlineData("3", 3)]
    [InlineData("3.000", 3)]
    [InlineData("0", 0)]
    public void A_whole_quantity_is_the_same_number_at_any_scale(string quantity, int expected) =>
        WholeQuantity.Of(Parse(quantity), "Contract").ShouldBe(expected);

    [Theory]
    [InlineData("1.25")]
    [InlineData("0.001")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    public void A_quantity_the_store_would_cut_is_refused_naming_the_contract(string quantity) =>
        Should
            .Throw<ContractMappingException>(() => WholeQuantity.Of(Parse(quantity), "Contract"))
            .Message.ShouldContain("Contract");

    private static decimal Parse(string quantity) => decimal.Parse(quantity, CultureInfo.InvariantCulture);
}
