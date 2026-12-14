using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders.Pricing;
using Ordering.Infrastructure;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>The deployment's charges as the host binds and refuses them (ADR-345).</summary>
public class PricingOptionsTests
{
    private const string Pricing = "Ordering:Pricing";

    private static PricingOptions Bound(params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = new()
        {
            ["ConnectionStrings:Ordering"] = "Server=none;Database=Ordering;",
            ["ConnectionStrings:RabbitMq"] = "amqp://none",
            ["ConnectionStrings:RedisCache"] = "redis.invalid:6379",
            ["ConnectionStrings:RedisCoordination"] = "redis.invalid:6380",
            ["Ordering:Jurisdiction:Tax:DefaultCategory"] = "ordinary",
            ["Ordering:Jurisdiction:Tax:Rates:ordinary"] = "0.17"
        };
        foreach ((string key, string value) in settings)
            values[$"{Pricing}:{key}"] = value;

        ServiceCollection services = new();
        services.AddOrderingInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<PricingOptions>();
    }

    [Fact]
    public void A_host_that_sets_nothing_charges_nothing_beside_the_goods()
    {
        PricingOptions pricing = Bound();

        pricing.Delivery.Charges.ShouldBeEmpty();
        pricing.TipTaxCategory.ShouldBeNull();
    }

    [Fact]
    public void Each_currencys_charge_and_threshold_bind_from_the_hosts_configuration()
    {
        PricingOptions pricing = Bound(
            ("TipTaxCategory", "ordinary"),
            ("Delivery:TaxCategory", "ordinary"),
            ("Delivery:Charges:EUR:Amount", "4.95"),
            ("Delivery:Charges:EUR:WaivedAbove", "50"),
            ("Delivery:Charges:JPY:Amount", "0"));

        pricing.TipTaxCategory.ShouldBe("ordinary");
        pricing.Delivery.TaxCategory.ShouldBe("ordinary");
        pricing.Delivery.Charges["EUR"].Amount.ShouldBe(4.95m);
        pricing.Delivery.Charges["EUR"].WaivedAbove.ShouldBe(50m);
        pricing.Delivery.Charges["JPY"].Amount.ShouldBe(0m);
        pricing.Delivery.Charges["JPY"].WaivedAbove.ShouldBeNull();
    }

    [Theory]
    [InlineData("Delivery:Charges:EUR:WaivedAbove", "50", "Delivery:Charges:EUR:Amount")]
    [InlineData("Delivery:Charges:EUR:Amount", "-1", "Delivery:Charges:EUR:Amount")]
    [InlineData("Delivery:Charges:JPY:Amount", "4.95", "Delivery:Charges:JPY:Amount")]
    [InlineData("Delivery:Charges:EUR:Amount", "1000000000000000", "Delivery:Charges:EUR:Amount")]
    [InlineData("Delivery:Charges:eur:Amount", "4.95", "Delivery:Charges:eur")]
    [InlineData("Delivery:Charges:EURO:Amount", "4.95", "Delivery:Charges:EURO")]
    [InlineData("Delivery:TaxCategory", "unheard-of", "Delivery:TaxCategory")]
    [InlineData("TipTaxCategory", "unheard-of", "TipTaxCategory")]
    public void A_charge_no_order_could_bear_refuses_the_host(string key, string value, string named) =>
        Should.Throw<OptionsValidationException>(() => Bound((key, value)))
            .Message.ShouldContain($"{Pricing}:{named}");

    [Theory]
    [InlineData("Delivery:Charges:EUR:Amount", "4.95")]
    [InlineData("Delivery:TaxCategory", "ordinary")]
    public void The_built_in_rules_charges_beside_an_external_service_refuse_the_host(string key, string value) =>
        Should.Throw<OptionsValidationException>(() => Bound(("Mode", "External"), (key, value)))
            .Message.ShouldContain($"{Pricing}:Delivery");

    [Fact]
    public void A_mode_nobody_wrote_refuses_the_host() =>
        Should.Throw<OptionsValidationException>(() => Bound(("Mode", "7"))).Message.ShouldContain($"{Pricing}:Mode");

    [Fact]
    public void A_threshold_no_total_could_equal_refuses_the_host() =>
        Should.Throw<OptionsValidationException>(
            () => Bound(("Delivery:Charges:EUR:Amount", "4.95"), ("Delivery:Charges:EUR:WaivedAbove", "49.999")))
            .Message.ShouldContain($"{Pricing}:Delivery:Charges:EUR:WaivedAbove");
}
