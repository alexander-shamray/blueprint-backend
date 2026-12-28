using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Infrastructure;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>How long a price is held as the host binds and refuses it.</summary>
public class PriceHoldOptionsTests
{
    private const string Section = "Ordering:PriceHold";

    private const string Minimum = "Rules:0:Window";

    private static PriceHoldRules Bound(params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = new()
        {
            ["ConnectionStrings:Ordering"] = "Server=none;Database=Ordering;",
            ["ConnectionStrings:RabbitMq"] = "amqp://none",
            ["ConnectionStrings:RedisCache"] = "redis.invalid:6379",
            ["ConnectionStrings:RedisCoordination"] = "redis.invalid:6380"
        };
        foreach ((string key, string value) in settings)
            values[key.StartsWith("Saga:", StringComparison.Ordinal) ? key : $"{Section}:{key}"] = value;

        ServiceCollection services = new();
        services.AddLogging();
        services.AddOrderingInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IPriceHoldRules>().Current;
    }

    /// <summary>One rule that is right, for a test to spoil a member of.</summary>
    private static (string Key, string Value)[] ARule(params (string Key, string Value)[] changed) =>
    [
        ("Rules:0:Currency", "KZT"),
        ("Rules:0:Measure", "UnitPrice"),
        ("Rules:0:From", "50000"),
        (Minimum, "00:10:00"),
        .. changed
    ];

    [Fact]
    public void A_host_that_sets_nothing_holds_no_price()
    {
        PriceHoldRules rules = Bound();

        rules.Rules.ShouldBeEmpty();
        (rules with { Rules = PriceHoldRules.Off.Rules }).ShouldBe(PriceHoldRules.Off);
    }

    [Fact]
    public void The_rules_bind_with_the_bounds_each_leaves_out()
    {
        PriceHoldRules rules = Bound(
        [
            .. ARule(),
            ("Enabled", "true"),
            ("DefaultWindow", "00:20:00"),
            ("ConsentTimeout", "00:05:00"),
            ("OverallLimit", "01:30:00"),
            ("Rules:1:Currency", "EUR"),
            ("Rules:1:Measure", "OrderTotal"),
            ("Rules:1:Below", "99.5"),
            ("Rules:1:Window", "00:40:00")
        ]);

        rules.Enabled.ShouldBeTrue();
        rules.DefaultWindow.ShouldBe(TimeSpan.FromMinutes(20));
        rules.ConsentTimeout.ShouldBe(TimeSpan.FromMinutes(5));
        rules.OverallLimit.ShouldBe(TimeSpan.FromMinutes(90));
        rules.Rules.ShouldBe(
        [
            new PriceHoldRule("KZT", PriceMeasure.UnitPrice, 50_000m, null, TimeSpan.FromMinutes(10)),
            new PriceHoldRule("EUR", PriceMeasure.OrderTotal, null, 99.5m, TimeSpan.FromMinutes(40))
        ]);
    }

    [Theory]
    [InlineData("DefaultWindow", "00:09:59", "DefaultWindow")]
    [InlineData("ConsentTimeout", "00:00:59", "ConsentTimeout")]
    [InlineData("OverallLimit", "00:34:59", "OverallLimit")]
    [InlineData("OverallLimit", "4000.00:00:00", "OverallLimit")]
    [InlineData("OverallLimit", "-10675199.02:48:05", "OverallLimit")]
    [InlineData("DefaultWindow", "10675199.02:48:05", "DefaultWindow")]
    [InlineData("Enabled", "perhaps", "Enabled")]
    [InlineData("Rules", "EUR", "Rules")]
    public void A_value_outside_its_bounds_refuses_the_host_and_names_its_key(
        string key,
        string value,
        string named) =>
        Refusal((key, value)).ShouldContain($"{Section}:{named}");

    [Theory]
    [InlineData("Window", "00:09:59", "Window")]
    [InlineData("Window", "soon", "Window")]
    [InlineData("Currency", "kzt", "Currency")]
    [InlineData("Currency", "", "Currency")]
    [InlineData("Measure", "Weight", "Measure")]
    [InlineData("Measure", "7", "Measure")]
    [InlineData("From", "-1", "From")]
    [InlineData("Below", "50000", "Below")]
    public void A_rule_that_could_not_be_meant_refuses_the_host_and_is_never_left_out(
        string member,
        string value,
        string named) =>
        Refusal(ARule(($"Rules:0:{member}", value))).ShouldContain($"{Section}:Rules:0:{named}");

    [Theory]
    [InlineData("Currency")]
    [InlineData("Measure")]
    [InlineData("From")]
    [InlineData("Window")]
    public void A_rule_that_leaves_out_what_it_needs_refuses_the_host(string member) =>
        Refusal([.. ARule().Where(setting => setting.Key != $"Rules:0:{member}")])
            .ShouldContain($"{Section}:Rules:0");

    [Fact]
    public void The_limit_leaves_time_after_the_longest_window_to_answer_and_to_pay()
    {
        Bound(ARule((Minimum, "00:40:00"))).Rules.Count.ShouldBe(1);

        Refusal(ARule((Minimum, "00:40:01"))).ShouldContain($"{Section}:OverallLimit");
    }

    [Theory]
    [InlineData("00:10:00")]
    [InlineData("00:11:00")]
    public void A_stock_timeout_a_hold_could_end_before_refuses_the_host(string delay) =>
        Refusal(("Saga:StockTimeoutDelay", delay)).ShouldContain("Saga:StockTimeoutDelay");

    private static string Refusal(params (string Key, string Value)[] settings)
    {
        Exception refused = Should.Throw<Exception>(() => Bound(settings));

        refused.ShouldBeAssignableTo<OptionsValidationException>(refused.ToString());
        return refused.Message;
    }
}
