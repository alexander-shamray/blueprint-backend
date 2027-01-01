// Removed with: Ordering
using Web.Bff.Assistant;
using Web.Bff.Endpoints;
using Web.Bff.Orders;

// The buyer's orders: ADR-051's projection, the read over it, and what answers from that read (ADR-456).
public partial class Program
{
    static partial void AddOrders(IServiceCollection services, bool assistantOnly)
    {
        if (!assistantOnly)
            services.AddOrderProjection();

        // E.6.10's read over the projection; a singleton, as the connection factory it holds is (§6.5).
        services.AddSingleton<OrderReader>();

        // ADR-108's stream over that read; it holds no state of its own between polls, so a singleton is safe.
        services.AddSingleton<OrderEventStream>();
        services.AddRateLimiter(o => o.AddPolicy(OrderStreamPolicy.Name, new OrderStreamPolicy()));   // ADR-222

        services.AddCustomerTools<CustomerReadTools>();
    }

    static partial void MapOrders(WebApplication app) =>
        app.MapOrderEndpoints();   // E.6.10 — ADR-051's projection, no hop
}
