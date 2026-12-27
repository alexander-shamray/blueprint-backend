using Common.Application;

namespace Receipts.Application.Orders.RecordPaymentCaptured;

public sealed record RecordPaymentCapturedCommand(
    Guid OrderId,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset CapturedAt,
    string? Channel = null,
    decimal Returning = 0m,
    int Sequence = 0) : ICommand<Result>;
