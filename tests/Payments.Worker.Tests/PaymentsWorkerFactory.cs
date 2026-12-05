extern alias Worker;

using Common.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Payments.Worker.Tests;

/// <summary>The real worker host over a caller-supplied database (§12.4).</summary>
/// <remarks>Here and not in the support project, which already holds the API's <c>Program</c> (ADR-244).</remarks>
public class PaymentsWorkerFactory(string connectionString) : WebApplicationFactory<Worker::Program>
{
    /// <summary>The authority every host must name (§11.3); <c>.invalid</c> never resolves.</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>Settings a test adds to the host's, such as an option under test.</summary>
    protected virtual IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>();

    /// <summary>Supplies only §7.1's runtime connection; the host reads no broker and no provider.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder
            .UseSetting("ConnectionStrings:Payments", connectionString)
            .UseSetting(AuthenticationExtensions.AuthorityKey, UnreachableAuthority);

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
