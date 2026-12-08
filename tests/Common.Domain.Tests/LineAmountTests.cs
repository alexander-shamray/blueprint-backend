using Common.Domain;
using Shouldly;
using Xunit;

namespace Common.Domain.Tests;

/// <summary>ADR-268's one function, against the exponents ADR-067 gives it.</summary>
public class LineAmountTests
{
    [Theory]
    [InlineData(0.50, 0.25, 0.12)]
    [InlineData(0.50, 0.75, 0.38)]
    [InlineData(4.99, 0.333, 1.66)]
    [InlineData(19.99, 3, 59.97)]
    public void A_two_place_currency_rounds_a_half_to_the_even_hundredth(
        decimal unitPrice,
        decimal quantity,
        decimal expected)
    {
        LineAmount.Of(unitPrice, quantity, "EUR").ShouldBe(expected);
    }

    [Theory]
    [InlineData(101, 0.5, 50)]
    [InlineData(103, 0.5, 52)]
    [InlineData(150, 3, 450)]
    public void A_currency_with_no_minor_unit_rounds_a_half_to_the_even_whole(
        decimal unitPrice,
        decimal quantity,
        decimal expected)
    {
        LineAmount.Of(unitPrice, quantity, "JPY").ShouldBe(expected);
    }

    [Fact]
    public void A_three_place_currency_keeps_its_third_place()
    {
        LineAmount.Of(1.235m, 0.5m, "KWD").ShouldBe(0.618m);
    }
}
