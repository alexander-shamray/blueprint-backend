using Common.Domain;
using Shouldly;
using Xunit;

namespace Common.Domain.Tests;

/// <summary>ADR-268's table: how finely a quantity may be written in each unit.</summary>
public class UnitsOfMeasureTests
{
    [Theory]
    [InlineData("C62", 0)]
    [InlineData("GRM", 0)]
    [InlineData("KGM", 3)]
    [InlineData("LTR", 3)]
    [InlineData("MTR", 3)]
    public void A_listed_unit_answers_its_decimal_places(string unit, int places)
    {
        UnitsOfMeasure.DecimalPlacesOf(unit).ShouldBe(places);
        places.ShouldBeLessThanOrEqualTo(UnitsOfMeasure.MaxDecimalPlaces, "a quantity's column has that scale");
    }

    [Theory]
    [InlineData("LBR")]
    [InlineData("kgm")]
    [InlineData("")]
    public void An_unlisted_code_has_no_default(string unit)
    {
        UnitsOfMeasure.DecimalPlacesOf(unit).ShouldBeNull();
    }
}
