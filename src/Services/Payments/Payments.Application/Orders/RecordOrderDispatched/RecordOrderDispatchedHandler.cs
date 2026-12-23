using Common.Application;
using Payments.Domain.Orders;

namespace Payments.Application.Orders.RecordOrderDispatched;

/// <summary>Stamps the despatch in a unit of its own, so a capture refused or faulted keeps it (ADR-373).</summary>
public sealed class RecordOrderDispatchedHandler(IPaymentOrderStore orders)
    : ICommandHandler<RecordOrderDispatchedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderDispatchedCommand command, CancellationToken ct)
    {
        await orders.RecordDispatchedAsync(new OrderId(command.OrderId), command.DispatchedAt, ct);
        return Result.Success();
    }
}
