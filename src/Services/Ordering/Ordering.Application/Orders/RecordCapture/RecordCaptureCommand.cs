using Common.Application;

namespace Ordering.Application.Orders.RecordCapture;

/// <summary>Payments took money for the order (ADR-398).</summary>
/// <param name="OrderId">The order the money was taken for.</param>
/// <param name="Sequence">Which supplement it was, or zero for the order's first payment (ADR-372).</param>
/// <param name="Kept">What was taken, less what goes back at once (ADR-410).</param>
/// <remarks>Not <c>IIdempotentCommand</c>: a repeat records what is recorded already (ADR-398).</remarks>
public sealed record RecordCaptureCommand(Guid OrderId, int Sequence, decimal Kept) : ICommand<Result>;
