using System.Collections.Frozen;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.CancelUnfilledOrder;
using Ordering.Application.Orders.CheckHeldPrices;
using Ordering.Application.Orders.ConfirmOrder;
using Ordering.Application.Orders.ExpirePriceWait;
using Ordering.Application.Orders.FlagOrderForReview;
using Ordering.Application.Orders.MarkOrderPacked;
using Ordering.Application.Orders.MarkOrderShipped;
using Ordering.Application.Orders.RepriceOrder;
using Ordering.Domain.Orders;
using AmendOrder = Common.Contracts.Ordering.V2.AmendOrder;
using CancelUnfilledOrder = Common.Contracts.Ordering.V2.CancelUnfilledOrder;
using CheckHeldPrices = Common.Contracts.Ordering.V2.CheckHeldPrices;
using ExpirePriceWait = Common.Contracts.Ordering.V2.ExpirePriceWait;
using MarkOrderPacked = Common.Contracts.Ordering.V2.MarkOrderPacked;
using RepriceOrder = Common.Contracts.Ordering.V2.RepriceOrder;

namespace Ordering.Infrastructure.Messaging;

/// <summary>One mapper per command in §3.2's Accepts column: the wire-to-command boundary (§9.4).</summary>
/// <remarks>
/// A failed parse throws <see cref="ContractMappingException"/>, which neither command endpoint retries
/// (§9.8). A command with a second way in, over HTTP, is given its origin here (§11.4).
/// </remarks>
public sealed class CancelOrderMapper : ICommandMessageMapper<CancelOrder, CancelOrderCommand>
{
    public CancelOrderCommand Map(CancelOrder message)
    {
        // The same parse the endpoint uses (§11.4), failing differently: a
        // sibling service sending a code we do not know is a deployment
        // problem, and no amount of backoff resolves it.
        if (!CancellationReasons.TryParse(message.Reason, out CancellationReason reason))
        {
            throw new ContractMappingException(
                $"Unknown cancellation reason '{message.Reason}' on {nameof(CancelOrder)}.");
        }

        // CommandOrigin.System, written by a mapper and nowhere else. The message
        // carries no origin field, so nothing a peer sends can forge one —
        // arriving on this service's command queue is what earns it (§11.4).
        return new CancelOrderCommand(message.OrderId, reason, CommandOrigin.System);
    }
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class ConfirmOrderMapper : ICommandMessageMapper<ConfirmOrder, ConfirmOrderCommand>
{
    public ConfirmOrderCommand Map(ConfirmOrder message)
    {
        // A malformed contract, not a domain rejection: a refusal would be acked (§9.8), and this belongs in the
        // error queue on the first attempt.
        try
        {
            return new ConfirmOrderCommand(
                message.OrderId,
                PaymentReference.Of(message.PaymentReference),
                message.HeldAmount);
        }
        catch (DomainException e)
        {
            throw new ContractMappingException($"Unusable payment reference on {nameof(ConfirmOrder)}.", e);
        }
    }
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class MarkOrderShippedMapper : ICommandMessageMapper<MarkOrderShipped, MarkOrderShippedCommand>
{
    public MarkOrderShippedCommand Map(MarkOrderShipped message)
    {
        try
        {
            return new MarkOrderShippedCommand(message.OrderId, TrackingNumber.Of(message.TrackingNumber));
        }
        catch (DomainException e)
        {
            throw new ContractMappingException($"Unusable tracking number on {nameof(MarkOrderShipped)}.", e);
        }
    }
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class CheckHeldPricesMapper : ICommandMessageMapper<CheckHeldPrices, CheckHeldPricesCommand>
{
    public CheckHeldPricesCommand Map(CheckHeldPrices message) => new(message.OrderId, message.Attempt);
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class RepriceOrderMapper : ICommandMessageMapper<RepriceOrder, RepriceOrderCommand>
{
    public RepriceOrderCommand Map(RepriceOrder message) => new(message.OrderId, message.Attempt);
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class ExpirePriceWaitMapper : ICommandMessageMapper<ExpirePriceWait, ExpirePriceWaitCommand>
{
    public ExpirePriceWaitCommand Map(ExpirePriceWait message) => new(message.OrderId, message.Attempt);
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class MarkOrderPackedMapper
    : ICommandMessageMapper<MarkOrderPacked, MarkOrderPackedCommand>
{
    public MarkOrderPackedCommand Map(MarkOrderPacked message) =>
        new(message.OrderId, CommandOrigin.System);
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class CancelUnfilledOrderMapper
    : ICommandMessageMapper<CancelUnfilledOrder, CancelUnfilledOrderCommand>
{
    public CancelUnfilledOrderCommand Map(CancelUnfilledOrder message) =>
        new(message.OrderId, message.Revision);
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class AmendOrderMapper : ICommandMessageMapper<AmendOrder, AmendOrderCommand>
{
    public AmendOrderCommand Map(AmendOrder message)
    {
        // A missing list is a malformed contract; an empty one moves no quantity, and may only add (ADR-319, ADR-334).
        if (message.Lines is null)
            throw new ContractMappingException($"No lines on {nameof(AmendOrder)}.");

        // The amendment's identity, which an empty one would share with every sender that left it out.
        if (message.AmendmentId == Guid.Empty)
            throw new ContractMappingException($"An empty amendment id on {nameof(AmendOrder)}.");

        // More than an order holds, which the validator would refuse as a fault the endpoint retries.
        if (message.Lines.Count > OrderLimits.MaxLines || message.Added?.Count > OrderLimits.MaxLines)
            throw new ContractMappingException($"Over {OrderLimits.MaxLines} lines on {nameof(AmendOrder)}.");

        // Refused here, since reading a null line's members would throw a fault the endpoint retries.
        if (message.Lines.Any(l => l is null) || message.Added?.Any(l => l is null) is true)
            throw new ContractMappingException($"A null line on {nameof(AmendOrder)}.");

        // No location of Inventory's, and a validator's refusal is a fault the endpoint retries.
        if (message.Lines.Any(l => l.LocationId == Guid.Empty))
            throw new ContractMappingException($"An empty location id on {nameof(AmendOrder)}.");

        return new AmendOrderCommand(
            message.OrderId,
            message.AmendmentId,
            [.. message.Lines.Select(l => new AmendedQuantity(l.LineId, l.Quantity, l.LocationId))],
            CommandOrigin.System,
            message.Added?
                .Select(l => new AddedProduct(l.ProductId, l.Quantity, l.ReplacesLineId, l.LocationId))
                .ToArray());
    }
}

/// <inheritdoc cref="CancelOrderMapper"/>
public sealed class FlagOrderForReviewMapper
    : ICommandMessageMapper<FlagOrderForReview, FlagOrderForReviewCommand>
{
    /// <summary>The closed vocabulary of <see cref="ReviewReasons"/>, listed so that it can refuse.</summary>
    /// <remarks>
    /// An unknown code would open a second <c>ordering.OrderReviews</c> row nobody resolves (§9.6). A reason
    /// added here reaches an older consumer's error queue on the first attempt, so it ships consumer-first (ADR-026).
    /// </remarks>
    public static readonly FrozenSet<string> Known = FrozenSet.Create(
        StringComparer.Ordinal,
        ReviewReasons.NotDespatched,
        ReviewReasons.StockNotReleased,
        ReviewReasons.PaymentAuthorisedDuringCompensation,
        ReviewReasons.CancelledAfterConfirmation,
        ReviewReasons.NotConfirmed,
        ReviewReasons.PaymentAfterCancellation,
        ReviewReasons.CaptureFailed,
        ReviewReasons.RefundFailed,
        ReviewReasons.ReceiptFailed);

    public FlagOrderForReviewCommand Map(FlagOrderForReview message)
    {
        if (!Known.Contains(message.Reason))
        {
            throw new ContractMappingException(
                $"Unknown review reason '{message.Reason}' on {nameof(FlagOrderForReview)}.");
        }

        return new FlagOrderForReviewCommand(message.OrderId, message.Reason);
    }
}
