using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.TakeCapture;

/// <summary>The unit of work of a capture, answering what it came to (ADR-261).</summary>
/// <remarks>Not keyed: the status it finds under the intent's lock stops a second capture (ADR-257).</remarks>
/// <param name="Amount">Null for the payment's share of the order's total (ADR-372).</param>
/// <param name="Currency">Null with a null amount; otherwise held to the intent's.</param>
/// <param name="AfterDespatch">Of the first payment, asks only which supplements a despatch left; a supplement takes
/// no more than the order still owes.</param>
public sealed record TakeCaptureCommand(
    PaymentIntentId Payment,
    decimal? Amount,
    string? Currency,
    bool AfterDespatch = false)
    : ICommand<Result<CaptureOutcome>>;

/// <summary>What <see cref="TakeCaptureCommand"/> came to, and the channel it came to it on.</summary>
/// <param name="Outcome">One of this record's codes.</param>
/// <param name="Supplements">After the first payment, the order's supplements still to capture; else null.</param>
/// <param name="Refused">Why the first payment was not asked for, where supplements are still to capture.</param>
public sealed record CaptureOutcome(
    string Channel,
    string Outcome,
    IReadOnlyList<int>? Supplements = null,
    Error? Refused = null)
{
    /// <summary>The money was taken.</summary>
    public const string Captured = "captured";

    /// <summary>The provider refused for good, whatever its reason.</summary>
    public const string Declined = "declined";

    /// <summary>The order's cancellation had released the authorisation, so nobody was asked.</summary>
    public const string Voided = "voided";

    /// <summary>An earlier trigger ended it, or its money is due on delivery (ADR-271): nothing changed.</summary>
    public const string Unchanged = "unchanged";
}
