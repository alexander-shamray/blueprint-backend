using Receipts.Domain.Documents;

namespace Receipts.Domain.Orders;

/// <summary>A receipt a pass holds, with the order that ends it.</summary>
public sealed record LeasedReceipt(OrderRecord Order, Receipt Receipt);
