using System.Globalization;
using Shouldly;
using Xunit;

namespace Common.Application.Tests;

/// <summary>A version 2 quantity: kept when its column holds it exactly, refused when not (ADR-282).</summary>
public class ExactQuantityTests
{
    [Theory]
    [InlineData("3")]
    [InlineData("1.25")]
    [InlineData("0.001")]
    [InlineData("2147483648")]
    public void A_quantity_within_the_columns_places_is_kept(string quantity) =>
        ExactQuantity.Of(Parse(quantity), "Contract").ShouldBe(Parse(quantity));

    [Theory]
    [InlineData("0.0001")]
    [InlineData("1.2345")]
    public void A_quantity_finer_than_any_unit_is_refused_naming_the_contract(string quantity) =>
        Should
            .Throw<ContractMappingException>(() => ExactQuantity.Of(Parse(quantity), "Contract"))
            .Message.ShouldContain("Contract");

    private static decimal Parse(string quantity) => decimal.Parse(quantity, CultureInfo.InvariantCulture);
}
