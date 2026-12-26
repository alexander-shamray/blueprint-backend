using Common.Application;
using Microsoft.Extensions.Logging;
using Shipping.Application.Shipments;
using Shipping.Domain.Shipments;

namespace Shipping.Application.Privacy.EndWaitingShipment;

/// <summary>Ends a pending shipment whose address is being erased, which a worker would ask for again.</summary>
/// <remarks>
/// Booked or despatched, a shipment needs no address and is left to its carrier. One command per shipment, since a
/// transaction holds one aggregate (§2.3). Repeating it finds the shipment ended and changes nothing (ADR-052).
/// </remarks>
public sealed class EndWaitingShipmentHandler(
    IShipmentRepository shipments,
    TimeProvider clock,
    ILogger<EndWaitingShipmentHandler> log)
    : ICommandHandler<EndWaitingShipmentCommand, Result>
{
    // A log and not another pass: the key may be repeated only with the body it was sent with, and the address in
    // that body is what is being erased.
    private static readonly Action<ILogger, Guid, Guid, Exception?> BookingUnknown =
        LoggerMessage.Define<Guid, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(BookingUnknown)),
            "Shipment {ShipmentId} on order {OrderId} was ended by an erasure after a pass that may have booked it; " +
            "unless a later line says its booking was handed back, look for one at the carrier and cancel it there.");

    /// <summary>The reason the shipment ends with, beside the owner's and the carrier's refusals.</summary>
    public const string Reason = "personal_data_erased";

    public async Task<Result> HandleAsync(EndWaitingShipmentCommand command, CancellationToken ct)
    {
        Shipment? shipment = await shipments.GetByOrderAsync(new OrderId(command.OrderId), ct);

        if (shipment is null)
            return Result.Success();

        // Asked before the move, which ends the state it is asked of.
        bool mayBeBooked = shipment.MayHoldUnansweredBooking;

        if (shipment.MarkUnfulfillable(Reason, clock.GetUtcNow()) && mayBeBooked)
            BookingUnknown(log, shipment.Id.Value, shipment.OrderId.Value, null);

        return Result.Success();
    }
}
