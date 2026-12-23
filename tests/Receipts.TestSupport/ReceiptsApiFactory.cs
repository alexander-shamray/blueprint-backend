using Receipts.TestSupport.Outbox;
using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Common.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Receipts.Infrastructure.Fiscal;
using Receipts.Infrastructure.Persistence;
using Receipts.Infrastructure.Retention;
using FiscalRegistration = Receipts.Infrastructure.Fiscal.DependencyInjection;

namespace Receipts.TestSupport;

/// <summary>The real Receipts host over caller-supplied dependencies (§12.4).</summary>
/// <param name="fiscalBaseUrl">The fiscal channel, which a suite that issues nothing leaves unreachable.</param>
/// <param name="issues">Whether the issuing worker runs on its timer; a suite of its passes drives them.</param>
/// <param name="receiptRetention">ADR-053's window, which a suite of the host's refusals leaves out.</param>
public class ReceiptsApiFactory(
    string connectionString,
    string rabbitConnectionString,
    string fiscalBaseUrl = "https://fiscal.invalid/",
    bool issues = false,
    string receiptRetention = ReceiptsApiFactory.InventedReceiptRetention)
    : WebApplicationFactory<Program>
{
    /// <summary>The authority every host must name (§11.3); <c>.invalid</c> never resolves.</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>§14.1's local default, which the simulator ignores.</summary>
    public const string LocalFiscalKey = "local-dev-fiscal";

    /// <summary>A second fiscal channel, served by the first's address with this as its path (ADR-363).</summary>
    public const string SecondFiscalChannel = "second";

    /// <summary>The payment channel whose sales go to <see cref="SecondFiscalChannel"/>.</summary>
    public const string SecondsPaymentChannel = "cash";

    public const string SellerName = "Example Shop";

    public const string SellerTaxId = "000000000";

    /// <summary>A window no jurisdiction uses, so a suite passing under it read its configuration (ADR-053).</summary>
    public const string InventedReceiptRetention = "37.00:00:00";

    /// <summary>The host's commit fault, disarmed until a test arms it.</summary>
    public ErasureCommitFault CommitFault { get; } = new();

    /// <summary>Held, so a host that refuses to start says why.</summary>
    protected override IHost CreateHost(IHostBuilder builder) => HeldStart.Create(builder);

    /// <summary>Supplies only §7.1's runtime connection; the host must not read <c>ReceiptsMigrator</c>.</summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseSetting("ConnectionStrings:Receipts", connectionString)
            .UseSetting("ConnectionStrings:RabbitMq", rabbitConnectionString)
            .UseSetting(AuthenticationExtensions.AuthorityKey, UnreachableAuthority)
            .UseSetting(FiscalRegistration.BaseUrlKey, fiscalBaseUrl)
            .UseSetting(FiscalRegistration.ApiKeyKey, LocalFiscalKey)
            .UseSetting(
                $"{FiscalRegistration.ChannelsKey}:{SecondFiscalChannel}:BaseUrl",
                $"{fiscalBaseUrl}{SecondFiscalChannel}")
            .UseSetting($"{FiscalRegistration.ChannelsKey}:{SecondFiscalChannel}:ApiKey", LocalFiscalKey)
            .UseSetting($"{FiscalRegistration.ByPaymentChannelKey}:{SecondsPaymentChannel}", SecondFiscalChannel)
            .UseSetting($"{FiscalOptions.SectionName}:{nameof(FiscalOptions.SellerName)}", SellerName)
            .UseSetting($"{FiscalOptions.SectionName}:{nameof(FiscalOptions.SellerTaxId)}", SellerTaxId)
            .UseSetting(
                $"{ReceiptsJurisdictionOptions.SectionName}:{nameof(ReceiptsJurisdictionOptions.ReceiptRetention)}",
                receiptRetention)
            .ConfigureServices(services =>
            {
                ConfigureAuthentication(services);
                services.ConfigureDbContext<ReceiptsDbContext>(o => o.AddInterceptors(CommitFault));

                // Only the outbox dispatcher: MassTransit's bus is a hosted service too. Left running, the dispatcher
                // drains rows underneath assertions about them; AddHostedService<T> is what sets ImplementationType.
                ServiceDescriptor hosted = services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(OutboxDispatcher));
                services.Remove(hosted);

                services.AddSingleton<OutboxDispatcher>();

                // §9.5's purge, removed by the same match, so a test that a row survives retention drives the pass.
                ServiceDescriptor purge = services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(RetentionPurgeService));
                services.Remove(purge);

                services.AddSingleton<RetentionPurgeService>();

                // ADR-053's, the same way: its pass at start would race a test's rows.
                services.Remove(services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(ReceiptsRetentionService)));
                services.AddSingleton<ReceiptsRetentionService>();

                if (!issues)
                {
                    services.Remove(services.Single(d =>
                        d.ServiceType == typeof(IHostedService) &&
                        d.ImplementationType == typeof(ReceiptIssuer)));
                    services.AddSingleton<ReceiptIssuer>();

                    // A suite that has the channel fail would open the breaker for the test after it.
                    services.PostConfigure<HttpStandardResilienceOptions>(
                        $"{FiscalHop.ClientName}-standard",
                        o => o.CircuitBreaker.MinimumThroughput = int.MaxValue);
                }

                // §9.4: added to rather than replaced, so a test cannot stage a type the real host would refuse.
                services
                    .Single(d => d.ServiceType == typeof(MessageTypeSource))
                    .ImplementationInstance
                    .ShouldBeSource()
                    .Add(typeof(AlwaysThrows).Assembly);

                // The projection handlers those events need; each layer scans itself (§6.2).
                services.AddPluggableFrom(typeof(AlwaysThrows).Assembly);
            });

    /// <summary>Swaps the JWT scheme for <see cref="TestAuthHandler"/> (§12.4); a host may override it.</summary>
    protected virtual void ConfigureAuthentication(IServiceCollection services)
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
}

file static class ServiceDescriptorExtensions
{
    /// <summary>The registered instance as itself, with a message a failed cast would not give.</summary>
    public static MessageTypeSource ShouldBeSource(this object? instance) =>
        instance as MessageTypeSource ??
            throw new InvalidOperationException(
                "MessageTypeSource is no longer registered as a singleton instance, so the test " +
                "assembly's events cannot be added to it before the map is built (§9.4).");
}
