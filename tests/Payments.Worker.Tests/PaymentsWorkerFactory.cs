extern alias Worker;

using Common.TestSupport;
using Common.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProviderRegistration = Payments.Infrastructure.Provider.DependencyInjection;

namespace Payments.Worker.Tests;

/// <summary>The real worker host over a caller-supplied database (§12.4).</summary>
/// <remarks>Here and not in the support project, which already holds the API's <c>Program</c> (ADR-250).</remarks>
public class PaymentsWorkerFactory(string connectionString, string providerBaseUrl = "http://psp.invalid/")
    : WebApplicationFactory<Worker::Program>
{
    /// <summary>The one channel a test host configures, named as the reference deployment names it.</summary>
    public const string Channel = "default";

    /// <summary>The authority every host must name (§11.3); <c>.invalid</c> never resolves.</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>Settings a test adds to the host's, such as an option under test.</summary>
    protected virtual IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>();

    /// <summary>Held, so a host that refuses to start says why.</summary>
    protected override IHost CreateHost(IHostBuilder builder) => HeldStart.Create(builder);

    /// <summary>Supplies §7.1's runtime connection and the one channel; the host reads no broker.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder
            .UseSetting("ConnectionStrings:Payments", connectionString)
            .UseSetting(AuthenticationExtensions.AuthorityKey, UnreachableAuthority)
            .UseSetting(ProviderRegistration.DefaultChannelKey, Channel)
            .UseSetting(ProviderRegistration.BaseUrlKey(Channel), providerBaseUrl)
            .UseSetting(ProviderRegistration.ApiKeyKey(Channel), "local-dev-psp");

        foreach ((string key, string value) in Settings)
            builder.UseSetting(key, value);

        // Every loop comes off the timer and stays resolvable, so a test drives a pass and nothing runs under it.
        builder.ConfigureServices(services =>
        {
            ServiceDescriptor[] loops =
            [
                .. services.Where(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    typeof(BackgroundService).IsAssignableFrom(d.ImplementationType))
            ];

            foreach (ServiceDescriptor loop in loops)
            {
                services.Remove(loop);
                services.AddSingleton(loop.ImplementationType!);
            }
        });
    }
}
