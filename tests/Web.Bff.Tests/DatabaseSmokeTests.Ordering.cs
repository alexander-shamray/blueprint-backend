// Removed with: Ordering
namespace Web.Bff.Tests;

public sealed partial class DatabaseSmokeTests
{
    static partial void AddOrderMigrations(List<string> names) =>
        names.AddRange(
        [
            "IndexUnattributedOrders",
            "AddErasedOrders",
            "AddOrderErasedUnder",
            "CoverOwnedOrdersIndex",
            "AddOrderPaymentAction",
            "AddOrderCapture",
            "AddOrderRefunds",
            "WidenQuantitiesToDecimal",
            "AddProductNames",
            "AddOrderRevision",
            "AddOrderAmountsAndPacking",
            "AddOrderProposals",
            "AddOrderBreakdown",
            "AddOrderReceiptIssuedAt",
            "AddProposalPayments",
            "AddOrderLineId",
            "AddOrderPriceHold"
        ]);
}
