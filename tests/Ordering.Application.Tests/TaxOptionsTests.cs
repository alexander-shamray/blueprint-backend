using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Domain.Common;
using Ordering.Infrastructure;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>The deployment's tax table as the host binds and refuses it: a made-up jurisdiction's, with no line of code
/// changed for it (ADR-053, ADR-337).</summary>
public class TaxOptionsTests
{
    private const string Tax = "Ordering:Jurisdiction:Tax";

    private static TaxOptions Bound(params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = new()
        {
            ["ConnectionStrings:Ordering"] = "Server=none;Database=Ordering;",
            ["ConnectionStrings:RabbitMq"] = "amqp://none",
            ["ConnectionStrings:RedisCache"] = "redis.invalid:6379",
            ["ConnectionStrings:RedisCoordination"] = "redis.invalid:6380"
        };
        foreach ((string key, string value) in settings)
            values[$"{Tax}:{key}"] = value;

        ServiceCollection services = new();
        services.AddOrderingInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<TaxOptions>();
    }

    [Fact]
    public void A_host_that_sets_nothing_taxes_nothing()
    {
        TaxOptions tax = Bound();

        tax.PricesIncludeTax.ShouldBeTrue();
        tax.RateFor(null).ShouldBe(TaxRate.None);
        tax.RateFor("food").ShouldBe(TaxRate.None);
    }

    [Fact]
    public void A_category_the_table_lacks_and_no_category_take_the_defaults_rate()
    {
        TaxOptions tax = Bound(
            ("PricesIncludeTax", "false"),
            ("DefaultCategory", "ordinary"),
            ("Rates:ordinary", "0.17"),
            ("Rates:moon-cheese", "0.035"));

        tax.PricesIncludeTax.ShouldBeFalse();
        tax.RateFor("moon-cheese").ShouldBe(TaxRate.Of("moon-cheese", 0.035m));
        tax.RateFor("unheard-of").ShouldBe(TaxRate.Of("ordinary", 0.17m));
        tax.RateFor(null).ShouldBe(TaxRate.Of("ordinary", 0.17m));
    }

    [Theory]
    [InlineData("Rates:ordinary", "0.17", "DefaultCategory")]
    [InlineData("DefaultCategory", "ordinary", "DefaultCategory")]
    [InlineData("Rates:ordinary", "17", "Rates:ordinary")]
    [InlineData("Rates:Ordinary", "0.17", "Rates:Ordinary")]
    public void A_table_no_order_could_be_priced_by_refuses_the_host(string key, string value, string named) =>
        Should.Throw<OptionsValidationException>(() => Bound((key, value)))
            .Message.ShouldContain($"{Tax}:{named}");
}
