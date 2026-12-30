using Shipping.TestSupport;

namespace Platform.Composite.Tests;

/// <summary>What Shipping reads that no Compose unit gives it here.</summary>
public sealed partial class CompositeWorld
{
    partial void AddShipping(List<(string Host, string Key, string Value)> settings)
    {
        const string worker = "shipping-worker";
        settings.Add((worker, "Carrier:BaseUrl", Simulator(SimulatorMappings.Directory())));
        settings.Add((worker, "Carrier:ApiKey", ShippingWorkerFactory.LocalCarrierApiKey));
        settings.Add((worker, "Jurisdiction:AddressRetention", ShippingWorkerFactory.InventedAddressRetention));
        settings.Add((worker, "Jurisdiction:TrackingRetention", ShippingWorkerFactory.InventedTrackingRetention));
        settings.Add((worker, "Fulfilment:GiveUpAge", ShippingWorkerFactory.InventedGiveUpAge));
    }
}
