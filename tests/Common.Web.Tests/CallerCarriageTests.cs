using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What ADR-227's marker leaves in a container: one named value, and nothing a client is built from.</summary>
public class CallerCarriageTests
{
    [Fact]
    public void CarriesCaller_marks_the_client_it_is_called_on_and_no_other()
    {
        ServiceCollection services = new();
        services.AddHttpClient("forwards").CarriesCaller();
        services.AddHttpClient("own-credential");

        using ServiceProvider provider = services.BuildServiceProvider();
        IOptionsMonitor<CallerCarriage> carriage = provider.GetRequiredService<IOptionsMonitor<CallerCarriage>>();

        carriage.Get("forwards").CarriesCaller.ShouldBeTrue();
        carriage.Get("own-credential").CarriesCaller.ShouldBeFalse();
        carriage.Get("never-registered").CarriesCaller.ShouldBeFalse();
    }

    [Fact]
    public void CarriesCaller_adds_nothing_to_the_clients_own_pipeline()
    {
        ServiceCollection marked = new();
        marked.AddHttpClient("forwards").CarriesCaller();

        ServiceCollection plain = new();
        plain.AddHttpClient("forwards");

        marked
            .Select(service => service.ServiceType)
            .Except(plain.Select(service => service.ServiceType))
            .ShouldBe([typeof(IConfigureOptions<CallerCarriage>)]);
    }
}
