// Removed with: Ordering
using Ordering.Purchases.V1;
using Web.Bff;
using Web.Bff.Assistant;

// ADR-365's hop to Ordering, under the customer's own token, for the assistant's tool and the scan that read it.
public partial class Program
{
    static partial void AddOrdering(IServiceCollection services)
    {
        services.AddTransient<TurnCredentialHandler>();
        IHttpClientBuilder regular = AssistantHop.Budget.AddClient<RegularPurchases.RegularPurchasesClient>(
            services,
            RegularPurchasesHop.ClientName,
            RegularPurchasesHop.Address);
        regular.AddHttpMessageHandler<TurnCredentialHandler>();

        services.AddCustomerTools<RegularPurchasesTool>();
        services.AddSingleton<IRegularPurchases, OrderingRegularPurchases>();
    }
}
