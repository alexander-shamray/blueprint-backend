using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Domain;
using Shouldly;
using Xunit;

namespace Catalog.Domain.Tests;

/// <summary>ADR-295's net content and the price per kilogram or litre read from it, §12.3's way.</summary>
public class NetContentTests
{
    [Theory]
    [InlineData(0, NetContent.Gram)]
    [InlineData(-1, NetContent.Litre)]
    [InlineData(0.0001, NetContent.Kilogram)]
    [InlineData(100_000.001, NetContent.Millilitre)]
    [InlineData(1, "C62")]
    [InlineData(1, "kgm")]
    public void An_amount_or_unit_out_of_bound_is_refused(decimal amount, string unit)
    {
        Should.Throw<DomainException>(() => NetContent.Of(amount, unit));
    }

    [Theory]
    [InlineData(250, NetContent.Gram, "EUR", 10, 40, NetContent.Kilogram)]
    [InlineData(1.5, NetContent.Kilogram, "EUR", 6, 4, NetContent.Kilogram)]
    [InlineData(330, NetContent.Millilitre, "EUR", 0.99, 3, NetContent.Litre)]
    [InlineData(0.7, NetContent.Litre, "EUR", 10, 14.29, NetContent.Litre)]
    [InlineData(300, NetContent.Gram, "EUR", 1, 3.33, NetContent.Kilogram)]
    [InlineData(300, NetContent.Gram, "JPY", 100, 333, NetContent.Kilogram)]
    public void A_piece_is_priced_per_kilogram_or_litre_through_what_it_holds(
        decimal amount,
        string unit,
        string currency,
        decimal price,
        decimal expected,
        string per)
    {
        (Money Price, string Per)? perMeasure = NetContent.PricePerKilogramOrLitre(
            Money.Of(price, currency),
            UnitsOfMeasure.Piece,
            NetContent.Of(amount, unit));

        perMeasure.ShouldBe((Money.Of(expected, currency), per), "rounded to the currency's exponent (ADR-067)");
    }

    [Theory]
    [InlineData("KGM", 12.5, NetContent.Kilogram)]
    [InlineData("LTR", 2, NetContent.Litre)]
    [InlineData("GRM", 0.02, NetContent.Kilogram)]
    public void A_product_sold_by_mass_or_volume_is_priced_by_its_own_unit_whatever_it_holds(
        string saleUnit,
        decimal price,
        string per)
    {
        decimal expected = saleUnit == "GRM" ? price * 1000 : price;

        NetContent
            .PricePerKilogramOrLitre(Money.Of(price, "EUR"), saleUnit, NetContent.Of(1m, NetContent.Millilitre))
            .ShouldBe((Money.Of(expected, "EUR"), per));
    }

    [Fact]
    public void A_piece_with_no_net_content_and_a_length_have_no_price_per_measure()
    {
        NetContent.PricePerKilogramOrLitre(Money.Of(10m, "EUR"), UnitsOfMeasure.Piece, null).ShouldBeNull();
        NetContent.PricePerKilogramOrLitre(Money.Of(10m, "EUR"), "MTR", null).ShouldBeNull();
    }
}
