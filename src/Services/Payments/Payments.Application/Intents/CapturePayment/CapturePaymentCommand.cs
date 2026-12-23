using Common.Application;

namespace Payments.Application.Intents.CapturePayment;

/// <summary>Takes an authorised payment's money, for a dispatch or for an adopter's own amount (ADR-257).</summary>
/// <remarks>It opens no unit, so that what <c>TakeCaptureCommand</c> did is counted after its commit (§6.3).</remarks>
/// <param name="Amount">Null for the order's total; an amount is taken from its first payment (ADR-372).</param>
/// <param name="Currency">Null with a null amount; otherwise held to the intent's.</param>
/// <param name="AfterDespatch">Only for an order whose despatch is recorded: what it left to take (ADR-373).</param>
public sealed record CapturePaymentCommand(
    Guid OrderId,
    decimal? Amount,
    string? Currency,
    bool AfterDespatch = false)
    : ICommand<Result>, ISpansUnitsOfWork;
