using Common.Application;

namespace Ordering.Application.Orders.RecordCapture;

/// <summary>Payments took money for the order (ADR-398).</summary>
/// <remarks>Not <c>IIdempotentCommand</c>: a repeat records what is recorded already (ADR-398).</remarks>
public sealed record RecordCaptureCommand(Guid OrderId) : ICommand<Result>;
