// Removed with: Inventory
using Common.Infrastructure.Identity;
using Inventory.Stock.V1;
using Web.Bff;
using Web.Bff.Assistant;

// ADR-154's availability hop to Inventory, under this host's own credentials, and the assistant's tool over it.
public partial class Program
{
    static partial void AddInventory(IServiceCollection services)
    {
        AssistantHop.Budget.AddClient<Stock.StockClient, ClientCredentialsHandler>(
            services,
            StockHop.ClientName,
            StockHop.Address);
        services.AddCustomerTools<StockTool>();
    }
}
