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

    [Theory]
    [InlineData("KGM", 1.25, 0.1, 1.375)]
    [InlineData("KGM", 0.333, 0.1, 0.366)]
    [InlineData("KGM", 2, 0, 2)]
    [InlineData("KGM", 1, 1, 2)]
    [InlineData("C62", 3, 0.5, 4)]
    [InlineData("GRM", 999, 0.0005, 999)]
    public void A_bound_is_the_raised_quantity_cut_to_the_units_places(
        string unit,
        double quantity,
        double tolerance,
        double bound)
    {
        UnitsOfMeasure.UpperBound((decimal)quantity, (decimal)tolerance, unit).ShouldBe((decimal)bound);
    }

    [Theory]
    [InlineData("LBR", 0.1)]
    [InlineData("KGM", -0.1)]
    [InlineData("KGM", 1.5)]
    public void A_bound_refuses_an_unlisted_unit_and_a_tolerance_outside_zero_to_one(string unit, double tolerance)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => UnitsOfMeasure.UpperBound(1m, (decimal)tolerance, unit));
    }
}
