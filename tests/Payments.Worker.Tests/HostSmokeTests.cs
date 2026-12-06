using System.Net;
using Common.Infrastructure.Switching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Payments.Worker.Tests;

/// <summary>The host builds under <c>ValidateOnBuild</c> and serves its probes (§13.5).</summary>
public class HostSmokeTests(HostSmokeTests.UnreachableDatabaseFactory factory)
    : IClassFixture<HostSmokeTests.UnreachableDatabaseFactory>
{
    // .invalid never resolves, so the check fails on NXDOMAIN; Connect Timeout=1 bounds a resolver that answers.
    internal const string UnreachableSql =
        "Server=payments-sql.invalid,1433;Database=Payments;User Id=sa;" +
        "Password=not-a-real-password;Encrypt=False;Connect Timeout=1";

    public sealed class UnreachableDatabaseFactory() : PaymentsWorkerFactory(UnreachableSql);

    [Fact]
    public async Task Live_probe_returns_200()
    {
        // Also that readiness has not leaked into liveness (§13.5): the one check this host registers is unreachable.
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response =
            await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ready_probe_fails_while_the_database_is_unreachable()
    {
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response =
            await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public void Ready_probe_reports_the_sql_check_the_switches_and_no_bus()
    {
        // Registration, asserted directly, since unwired readiness and instant readiness look alike (§13.5).
        HealthCheckServiceOptions options = factory.Services
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value;

        // The whole list: a bus check here would say the worker took a broker ADR-250 does not give it.
        options.Registrations
            .Where(r => r.Tags.Contains("ready"))
            .Select(r => r.Name)
            .ShouldBe(["sql", OperatorSwitchHealthCheck.Name], ignoreOrder: true);
    }

    [Fact]
    public void Nothing_but_the_probes_is_served()
    {
        // The routes themselves, since a 401 is what an unmapped path and a guarded endpoint both answer (§11.4).
        string?[] routes =
        [
            .. factory.Services
                .GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Select(e => e.RoutePattern.RawText)
        ];

        routes.ShouldNotBeEmpty();
        routes.ShouldAllBe(route => route != null && route.StartsWith("/health/", StringComparison.Ordinal));
    }
}
