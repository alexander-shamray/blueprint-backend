using Common.Domain;
using Ordering.Domain.Common;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="TaxRate"/>: a line's tax, at either kind of price and any exponent (ADR-067, ADR-337).</summary>
public class TaxRateTests
{
    [Theory]
    [InlineData("12.00", "0.2", "EUR", true, "2.00")]
    [InlineData("12.00", "0.2", "EUR", false, "2.40")]
    [InlineData("9.99", "0.0725", "EUR", true, "0.68")]
    [InlineData("0.05", "0.1", "EUR", false, "0.00")]
    [InlineData("0.15", "0.1", "EUR", false, "0.02")]
    [InlineData("1000", "0.1", "JPY", true, "91")]
    [InlineData("105", "0.1", "JPY", false, "10")]
    [InlineData("115", "0.1", "JPY", false, "12")]
    [InlineData("10.00", "0", "EUR", false, "0.00")]
    public void Tax_is_in_the_amount_or_on_it_rounded_half_to_even_at_the_currencys_exponent(
        string amount,
        string rate,
        string currency,
        bool included,
        string expected)
    {
        TaxRate.Of("standard", D(rate)).On(Money.Of(D(amount), currency), included)
            .ShouldBe(Money.Of(D(expected), currency));
    }

    [Theory]
    [InlineData("standard", "-0.1")]
    [InlineData("standard", "1.01")]
    [InlineData("standard", "20")]
    [InlineData("standard", "0.1234567")]
    [InlineData(null, "0.2")]
    [InlineData("", "0.2")]
    [InlineData("Standard", "0.2")]
    [InlineData("zero rated", "0")]
    public void A_rate_or_category_no_table_could_hold_is_refused(string? category, string rate) =>
        Should.Throw<DomainException>(() => TaxRate.Of(category, D(rate)));

    [Fact]
    public void A_category_is_as_long_as_its_column_and_no_longer()
    {
        TaxRate.IsCategory(new string('a', TaxRate.CategoryMaxLength)).ShouldBeTrue();
        TaxRate.IsCategory(new string('a', TaxRate.CategoryMaxLength + 1)).ShouldBeFalse();
    }

    private static decimal D(string value) =>
        decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
