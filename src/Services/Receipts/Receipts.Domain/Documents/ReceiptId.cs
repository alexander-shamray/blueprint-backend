namespace Receipts.Domain.Documents;

public readonly record struct ReceiptId(Guid Value)
{
    public static ReceiptId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
