using Common.Application;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Takes an authorised payment's money, for a dispatch or for an adopter's own amount (ADR-257).</summary>
/// <remarks>Not keyed: the status <see cref="CapturePaymentHandler"/> finds under the lock stops a second.</remarks>
/// <param name="Amount">Null for the order's total, which is what a dispatch captures.</param>
/// <param name="Currency">Null with a null amount; otherwise held to the intent's.</param>
public sealed record CapturePaymentCommand(Guid OrderId, decimal? Amount, string? Currency) : ICommand<Result>;
