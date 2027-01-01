// Removed with: Ordering, Privacy
using Web.Bff.Privacy;

namespace Web.Bff.Orders;

public static partial class DependencyInjection
{
    // An erasure takes the customer's orders here too (ADR-092).
    static partial void AddOrderErasure(IServiceCollection services) =>
        services.AddScoped<IErasureStep, OrderErasure>();
}
