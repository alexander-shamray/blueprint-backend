extern alias CatalogApi;
extern alias ExchangeApi;
extern alias GatewayApi;
extern alias InventoryApi;
extern alias NotificationsApi;
extern alias NotificationsWorker;
extern alias OrderingApi;
extern alias PaymentsApi;
extern alias PaymentsWorker;
extern alias PrivacyApi;
extern alias ReceiptsApi;
extern alias ShippingWorker;
extern alias WebBff;

using Common.Web;

namespace Platform.Composite;

/// <summary>A host's own <c>Build</c>, as its <c>Program</c> declares it (ADR-226).</summary>
public delegate WebApplication HostBuild(string[] args, HostPlacement? placement);

/// <summary>Every host the composite host can run, under the name its Compose unit gives it (§14.1).</summary>
/// <remarks>The one list a new host joins; <c>HostTableTests</c> fails on a web host in <c>Platform.slnx</c>
/// that is not here. The order is the one they start in, each ready before the next, as the units'
/// <c>depends_on</c> gives the default form: §14.3's seed is published once, to the queues bound by then.
/// </remarks>
public static class HostTable
{
    public static IReadOnlyList<KeyValuePair<string, HostBuild>> All { get; } =
    [
        new("ordering-api", OrderingApi::Program.Build),
        new("web-bff", WebBff::Program.Build),
        new("payments-api", PaymentsApi::Program.Build),
        new("payments-worker", PaymentsWorker::Program.Build),
        new("privacy-api", PrivacyApi::Program.Build),
        new("notifications-api", NotificationsApi::Program.Build),
        new("notifications-worker", NotificationsWorker::Program.Build),
        new("shipping-worker", ShippingWorker::Program.Build),
        new("catalog-api", CatalogApi::Program.Build),
        new("inventory-api", InventoryApi::Program.Build),
        new("receipts-api", ReceiptsApi::Program.Build),
        new("exchange-api", ExchangeApi::Program.Build),
        new("gateway", GatewayApi::Program.Build)
    ];
}
