using Shipping.TestSupport;

namespace Platform.Composite.Tests;

/// <summary>What Shipping reads that no Compose unit gives it here.</summary>
public sealed partial class CompositeWorld
{
    /// <summary>The permission ADR-052's read asks of its caller, as the realm names it.</summary>
    public const string DeliveryAddress = "orders:delivery-address";

    partial void AddShipping(List<(string Host, string Key, string Value)> settings)
    {
        const string worker = "shipping-worker";
        // Tried and not set: every configuration built asks again, and a case may have narrowed it.
        Granted.TryAdd(worker, [DeliveryAddress]);
        settings.Add((worker, "Carrier:BaseUrl", Simulator(SimulatorMappings.Directory())));
        settings.Add((worker, "Carrier:ApiKey", ShippingWorkerFactory.LocalCarrierApiKey));
        settings.Add((worker, "Jurisdiction:AddressRetention", ShippingWorkerFactory.InventedAddressRetention));
        settings.Add((worker, "Jurisdiction:TrackingRetention", ShippingWorkerFactory.InventedTrackingRetention));
        settings.Add((worker, "Fulfilment:GiveUpAge", ShippingWorkerFactory.InventedGiveUpAge));
    }
}
