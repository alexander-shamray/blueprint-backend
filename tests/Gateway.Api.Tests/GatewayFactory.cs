using Common.TestSupport;
using Common.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Forwarder;

namespace Gateway.Api.Tests;

/// <summary>The real gateway over the shipped <c>appsettings.json</c> (§12.4), reaching no destination.</summary>
/// <remarks>A request that must cross the proxy takes <see cref="StubbedGatewayFactory"/> instead.</remarks>
public class GatewayFactory : WebApplicationFactory<Program>
{
    /// <summary>The authority every host over this <c>Program</c> must name (§11.3).</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>Configuration layered over the shipped <c>appsettings.json</c>.</summary>
    protected virtual IEnumerable<KeyValuePair<string, string>> AdditionalSettings => [];

    /// <summary>Held, so a host that refuses to start says why, and a disposed one is let go.</summary>
    protected override IHost CreateHost(IHostBuilder builder) => HeldStart.Create(builder);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting(AuthenticationExtensions.AuthorityKey, UnreachableAuthority);

        foreach ((string key, string value) in AdditionalSettings)
            builder.UseSetting(key, value);

        builder.ConfigureServices(ConfigureAuthentication);
        builder.ConfigureServices(services =>
            services.AddSingleton<IForwarderHttpClientFactory, LoopbackClientFactory>());
    }

    /// <summary>Swaps the JWT scheme for <see cref="TestAuthHandler"/> (§12.4), fetching no OIDC metadata.</summary>
    /// <remarks>Forbid falls back to the challenge scheme, so <see cref="TestAuthHandler"/> answers the 403.</remarks>
    private static void ConfigureAuthentication(IServiceCollection services)
    {
        services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
            o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
        });

        services
            .AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
    }

    /// <summary>Refuses every destination but a loopback one before its name is looked up.</summary>
    /// <remarks>
    /// Each cluster's health check (§10.2) dials its shipped name as soon as a host starts, and Windows asks the
    /// whole network for a name without a dot.
    /// </remarks>
    private sealed class LoopbackClientFactory : ForwarderHttpClientFactory
    {
        protected override HttpMessageHandler WrapHandler(
            ForwarderHttpClientContext context,
            HttpMessageHandler handler) =>
            new LoopbackHandler(base.WrapHandler(context, handler));
    }

    private sealed class LoopbackHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            request.RequestUri is { IsLoopback: true }
                ? base.SendAsync(request, cancellationToken)
                : throw new HttpRequestException($"A test reaches no {request.RequestUri?.Host}.");
    }
}
