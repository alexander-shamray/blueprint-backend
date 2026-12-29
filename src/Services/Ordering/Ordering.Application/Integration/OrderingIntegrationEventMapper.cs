using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Domain.RegularPurchases.Events;
using V2 = Common.Contracts.Ordering.V2;

namespace Ordering.Application.Integration;

/// <summary>§9.3's allow-list: an event absent from <see cref="Registry"/> never reaches the bus.</summary>
internal sealed class OrderingIntegrationEventMapper : IIntegrationEventMapper
{
    /// <summary>§3.2's Publishes column for Ordering, and exactly it.</summary>
    /// <remarks>
    /// No service subscribes to a confirmed stock or a lapsed claim (§3.2), and a shipped order would republish
    /// Shipping's <c>ShipmentDispatched</c> with two owners (§9.2).
    /// </remarks>
    private static readonly Dictionary<Type, Func<IDomainEvent, object>> Registry = new()
    {
        [typeof(OrderPlacedDomainEvent)] = e => ToContract((OrderPlacedDomainEvent)e),
        [typeof(OrderConfirmedDomainEvent)] = e => ToContract((OrderConfirmedDomainEvent)e),
        [typeof(OrderPackedDomainEvent)] = e => ToContract((OrderPackedDomainEvent)e),
        [typeof(OrderAmendedDomainEvent)] = e => ToContract((OrderAmendedDomainEvent)e),
        [typeof(OrderAmendmentProposedDomainEvent)] = e => ToContract((OrderAmendmentProposedDomainEvent)e),
        [typeof(OrderAmendmentAcceptedDomainEvent)] = e => ToContract((OrderAmendmentAcceptedDomainEvent)e),
        [typeof(OrderAmendmentClosedDomainEvent)] = e => ToContract((OrderAmendmentClosedDomainEvent)e),
        [typeof(OrderPriceHoldExtendedDomainEvent)] = e => ToContract((OrderPriceHoldExtendedDomainEvent)e),
        [typeof(OrderPricesMovedDomainEvent)] = e => ToContract((OrderPricesMovedDomainEvent)e),
        [typeof(OrderPriceProposedDomainEvent)] = e => ToContract((OrderPriceProposedDomainEvent)e),
        [typeof(OrderPriceProposalClosedDomainEvent)] = e => ToContract((OrderPriceProposalClosedDomainEvent)e),
        [typeof(OrderRepricedDomainEvent)] = e => ToContract((OrderRepricedDomainEvent)e),
        [typeof(OrderCancelledDomainEvent)] = e => ToContract((OrderCancelledDomainEvent)e),
        [typeof(RegularPurchasesRunningOutDomainEvent)] = e => ToContract((RegularPurchasesRunningOutDomainEvent)e)
    };

    public IReadOnlyList<object> Map(IReadOnlyList<IDomainEvent> domainEvents)
    {
        List<object> mapped = [];

        foreach (IDomainEvent domainEvent in domainEvents)
        {
            if (!Registry.TryGetValue(domainEvent.GetType(), out Func<IDomainEvent, object>? map))
                continue;                       // Unregistered → local-only. Not an error.

            mapped.Add(map(domainEvent));       // Registered and throwing → fails the command.
        }

        return mapped;
    }

    // One GUID for body, row, header and inbox key (§9.1); the correlation is the order, as §9.6's saga's is.
    // Version 2 alone, as no message is published in both (ADR-282).
    private static V2.OrderPlaced ToContract(OrderPlacedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        CustomerId = e.CustomerId.Value,
        TotalAmount = e.Total.Amount,
        AuthorisationAmount = (e.AuthorisationAmount ?? e.Total).Amount,
        Currency = e.Total.Currency,
        SubtotalAmount = e.Breakdown?.Subtotal.Amount,
        DiscountAmount = e.Breakdown?.Discounts?.Amount,
        ChargesAmount = e.Breakdown?.Charges?.Amount,
        TaxAmount = e.Breakdown?.Tax.Amount,
        PricesIncludeTax = e.Breakdown?.PricesIncludeTax,
        Charges = e.Charges?.Select(c => new V2.PlacedCharge(
            c.Kind,
            c.Amount.Amount,
            c.Discount.Amount,
            c.Tax.Category,
            c.Tax.Rate,
            c.Tax.Amount.Amount)).ToList(),
        Lines = [.. e.Lines.Select(l => new V2.PlacedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.Unit,
            l.Quantity,
            l.UnitPrice.Amount)
        {
            ProductName = l.ProductName,
            DiscountAmount = l.Discount?.Amount,
            TaxCategory = l.Tax?.Category,
            TaxRate = l.Tax?.Rate,
            TaxAmount = l.Tax?.Amount.Amount,
            LocationId = l.Location?.Value
        })],
        ErasedUnder = e.ErasedUnder,
        PriceHeldUntil = e.PriceHeldUntil,
        PriceLimit = e.PriceLimit,
        PaymentChannel = e.PaymentChannel
    };

    private static V2.OrderConfirmed ToContract(OrderConfirmedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        CustomerId = e.CustomerId.Value,
        TotalAmount = e.Total.Amount,
        Currency = e.Total.Currency,
        SubtotalAmount = e.Breakdown?.Subtotal.Amount,
        DiscountAmount = e.Breakdown?.Discounts?.Amount,
        ChargesAmount = e.Breakdown?.Charges?.Amount,
        TaxAmount = e.Breakdown?.Tax.Amount,
        PricesIncludeTax = e.Breakdown?.PricesIncludeTax,
        Charges = e.Charges?.Select(c => new V2.ConfirmedCharge(
            c.Kind,
            c.Amount.Amount,
            c.Discount.Amount,
            c.Tax.Category,
            c.Tax.Rate,
            c.Tax.Amount.Amount)).ToList(),
        // No shipping address, which stays inside the service that owns it (§11.7, ADR-035).
        Lines = [.. e.Lines.Select(l => new V2.ConfirmedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.Unit,
            l.Quantity,
            l.UnitPrice.Amount)
        {
            ProductName = l.ProductName,
            DiscountAmount = l.Discount?.Amount,
            TaxCategory = l.Tax?.Category,
            TaxRate = l.Tax?.Rate,
            TaxAmount = l.Tax?.Amount.Amount
        })],
        ErasedUnder = e.ErasedUnder
    };

    private static V2.OrderPacked ToContract(OrderPackedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        CustomerId = e.CustomerId?.Value,
        Revision = e.Revision,
        TotalAmount = e.Total.Amount,
        Currency = e.Total.Currency,
        SubtotalAmount = e.Breakdown?.Subtotal.Amount,
        DiscountAmount = e.Breakdown?.Discounts?.Amount,
        ChargesAmount = e.Breakdown?.Charges?.Amount,
        TaxAmount = e.Breakdown?.Tax.Amount,
        PricesIncludeTax = e.Breakdown?.PricesIncludeTax,
        Charges = e.Charges?.Select(c => new V2.PackedCharge(
            c.Kind,
            c.Amount.Amount,
            c.Discount.Amount,
            c.Tax.Category,
            c.Tax.Rate,
            c.Tax.Amount.Amount)).ToList(),
        Lines = [.. e.Lines.Select(l => new V2.PackedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.Unit,
            l.OrderedQuantity ?? l.Quantity,
            l.Quantity,
            l.UnitPrice.Amount)
        {
            ProductName = l.ProductName,
            DiscountAmount = l.Discount?.Amount,
            TaxCategory = l.Tax?.Category,
            TaxRate = l.Tax?.Rate,
            TaxAmount = l.Tax?.Amount.Amount,
            LocationId = l.Location?.Value,
            Batches = l.Batches?.Select(b => new V2.PackedBatch(b.Code, b.Quantity)).ToList()
        })],
        ErasedUnder = e.ErasedUnder,
        SupplementSequences = e.SupplementSequences
    };

    private static V2.OrderAmended ToContract(OrderAmendedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Revision = e.Revision,
        TotalAmount = e.Total.Amount,
        Currency = e.Total.Currency,
        SubtotalAmount = e.Breakdown?.Subtotal.Amount,
        DiscountAmount = e.Breakdown?.Discounts?.Amount,
        ChargesAmount = e.Breakdown?.Charges?.Amount,
        TaxAmount = e.Breakdown?.Tax.Amount,
        PricesIncludeTax = e.Breakdown?.PricesIncludeTax,
        Charges = e.Charges?.Select(c => new V2.AmendedCharge(
            c.Kind,
            c.Amount.Amount,
            c.Discount.Amount,
            c.Tax.Category,
            c.Tax.Rate,
            c.Tax.Amount.Amount)).ToList(),
        SupplementSequence = e.SupplementSequence,
        Lines = [.. e.Lines.Select(l => new V2.AmendedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.Unit,
            l.OrderedQuantity ?? l.Quantity,
            l.Quantity,
            l.UnitPrice.Amount)
        {
            ReplacesLineId = l.Replaces?.Value,
            ProductName = l.ProductName,
            DiscountAmount = l.Discount?.Amount,
            TaxCategory = l.Tax?.Category,
            TaxRate = l.Tax?.Rate,
            TaxAmount = l.Tax?.Amount.Amount,
            LocationId = l.Location?.Value
        })]
    };

    private static V2.OrderAmendmentProposed ToContract(OrderAmendmentProposedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ProposalId = e.ProposalId.Value,
        TotalAmount = e.Total.Amount,
        HeldAmount = e.HeldAmount.Amount,
        Currency = e.Total.Currency,
        SubtotalAmount = e.Breakdown?.Subtotal.Amount,
        DiscountAmount = e.Breakdown?.Discounts?.Amount,
        ChargesAmount = e.Breakdown?.Charges?.Amount,
        TaxAmount = e.Breakdown?.Tax.Amount,
        PricesIncludeTax = e.Breakdown?.PricesIncludeTax,
        Charges = e.Charges?.Select(c => new V2.ProposedCharge(
            c.Kind,
            c.Amount.Amount,
            c.Discount.Amount,
            c.Tax.Category,
            c.Tax.Rate,
            c.Tax.Amount.Amount)).ToList(),
        ExpiresAt = e.ExpiresAt,
        Lines = [.. e.Lines.Select(l => new V2.ProposedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.Unit,
            l.CurrentQuantity,
            l.Quantity,
            l.UnitPrice.Amount,
            l.Replaces?.Value)
        {
            ProductName = l.ProductName,
            DiscountAmount = l.Discount?.Amount,
            TaxCategory = l.Tax?.Category,
            TaxRate = l.Tax?.Rate,
            TaxAmount = l.Tax?.Amount.Amount
        })]
    };

    private static V2.OrderAmendmentAccepted ToContract(OrderAmendmentAcceptedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ProposalId = e.ProposalId.Value,
        TotalAmount = e.Total.Amount,
        Currency = e.Total.Currency,
        SupplementAmount = e.Supplement?.Amount.Amount,
        SupplementSequence = e.Supplement?.Sequence,
        SupplementExpiresAt = e.Supplement?.ExpiresAt
    };

    private static V2.OrderAmendmentClosed ToContract(OrderAmendmentClosedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ProposalId = e.ProposalId.Value,
        Outcome = ProposalStates.ToCode(e.Outcome),
        SupplementSequence = e.SupplementSequence
    };

    private static V2.OrderPriceHoldExtended ToContract(OrderPriceHoldExtendedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Attempt = e.Attempt,
        PriceHeldUntil = e.PriceHeldUntil
    };

    private static V2.OrderPricesMoved ToContract(OrderPricesMovedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Attempt = e.Attempt
    };

    private static V2.OrderPriceProposed ToContract(OrderPriceProposedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ProposalId = e.ProposalId.Value,
        Attempt = e.Attempt,
        HeldTotalAmount = e.HeldTotal.Amount,
        TotalAmount = e.Total.Amount,
        HeldAuthorisationAmount = e.HeldAuthorisationAmount.Amount,
        AuthorisationAmount = e.AuthorisationAmount.Amount,
        Currency = e.Total.Currency,
        ExpiresAt = e.ExpiresAt,
        Lines = [.. e.Lines.Select(l => new V2.ProposedPrice(
            l.LineId.Value,
            l.ProductId.Value,
            l.HeldUnitPrice.Amount,
            l.UnitPrice.Amount))]
    };

    private static V2.OrderPriceProposalClosed ToContract(OrderPriceProposalClosedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ProposalId = e.ProposalId.Value,
        // Its own words and not ProposalStates', whose "expired" leaves an order standing.
        Outcome = e.Outcome switch
        {
            ProposalState.Accepted => V2.PriceProposalOutcomes.Accepted,
            ProposalState.Declined => V2.PriceProposalOutcomes.Declined,
            ProposalState.Expired => V2.PriceProposalOutcomes.Unanswered,
            ProposalState.Cancelled => V2.PriceProposalOutcomes.Cancelled,
            _ => throw new InvalidOperationException($"No price proposal ends as {e.Outcome}.")
        }
    };

    private static V2.OrderRepriced ToContract(OrderRepricedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Attempt = e.Attempt,
        TotalAmount = e.Total.Amount,
        AuthorisationAmount = e.AuthorisationAmount.Amount,
        SubtotalAmount = e.Breakdown.Subtotal.Amount,
        DiscountAmount = e.Breakdown.Discounts?.Amount ?? 0m,
        ChargesAmount = e.Breakdown.Charges?.Amount ?? 0m,
        TaxAmount = e.Breakdown.Tax.Amount,
        Currency = e.Total.Currency,
        PriceHeldUntil = e.PriceHeldUntil,
        Lines = [.. e.Lines.Select(l => new V2.RepricedLine(
            l.LineId.Value,
            l.ProductId.Value,
            l.UnitPrice.Amount,
            l.Discount?.Amount ?? 0m,
            l.Tax?.Amount.Amount ?? 0m))],
        ProposalId = e.ProposalId?.Value,
        PreviousTotalAmount = e.PreviousTotal.Amount
    };

    private static OrderCancelled ToContract(OrderCancelledDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        CustomerId = e.CustomerId.Value,
        // The wire vocabulary through the one map that owns it, never the enum's member names (§9.6).
        Reason = CancellationReasons.ToCode(e.Reason),
        // An absent origin is §9.6's tolerance for payloads older than the field, not an identification.
        Origin = CancellationOrigins.ToCode(e.Origin),
        ErasedUnder = e.ErasedUnder
    };

    // No order is behind it, so the correlation is the reminder.
    private static V2.RegularPurchasesRunningOut ToContract(RegularPurchasesRunningOutDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.ReminderId,
        OccurredAt = e.OccurredAt,
        ReminderId = e.ReminderId,
        CustomerId = e.CustomerId.Value,
        ErasedUnder = e.ErasedUnder
    };
}
