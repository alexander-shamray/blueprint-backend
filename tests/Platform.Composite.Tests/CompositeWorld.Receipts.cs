using Receipts.TestSupport;

namespace Platform.Composite.Tests;

/// <summary>What Receipts reads that no Compose unit gives it here.</summary>
public sealed partial class CompositeWorld
{
    partial void AddReceipts(List<(string Host, string Key, string Value)> settings)
    {
        const string api = "receipts-api";
        settings.Add((api, "Fiscal:BaseUrl", Simulator(SimulatorMappings.Directory())));
        settings.Add((api, "Fiscal:ApiKey", ReceiptsApiFactory.LocalFiscalKey));
        settings.Add((api, "Fiscal:SellerName", ReceiptsApiFactory.SellerName));
        settings.Add((api, "Fiscal:SellerTaxId", ReceiptsApiFactory.SellerTaxId));
        settings.Add((api, "Jurisdiction:ReceiptRetention", ReceiptsApiFactory.InventedReceiptRetention));
    }
}
