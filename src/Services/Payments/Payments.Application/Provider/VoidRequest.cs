namespace Payments.Application.Provider;

/// <summary>The reversal of an authorisation already recorded against the payment.</summary>
/// <param name="AfterCancellation">
/// The void of a payment authorised after its order's cancellation, or its proposal's end, had already asked for
/// one: under the first key a provider would replay that answer and release nothing (ADR-255).
/// </param>
public sealed record VoidRequest(string Payment, string Reference, bool AfterCancellation = false)
{
    public string IdempotencyKey => AfterCancellation ? $"void-late:{Payment}" : $"void:{Payment}";
}
