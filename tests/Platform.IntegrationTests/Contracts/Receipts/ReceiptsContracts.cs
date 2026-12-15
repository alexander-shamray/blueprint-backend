using Common.Contracts.Receipts.V1;
using static Platform.IntegrationTests.Contracts.SampleValues;

namespace Platform.IntegrationTests.Contracts.Receipts;

/// <summary>Receipts' samples; it accepts no command (§3.2).</summary>
internal sealed class ReceiptsContracts : ContractContext
{
    public override string Service => "Receipts";

    public override IReadOnlyDictionary<Type, Func<object>> Samples { get; } = new Dictionary<Type, Func<object>>
    {
        [typeof(ReceiptIssued)] = () => new ReceiptIssued
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ReceiptId = Receipt,
            Kind = ReceiptKinds.Sale
        },
        [typeof(ReceiptFailed)] = () => new ReceiptFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            ReceiptId = Receipt,
            Kind = ReceiptKinds.Refund,
            Outcome = ReceiptOutcomes.Refused
        }
    };
}
