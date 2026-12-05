using Payments.Domain.Intents;

namespace Payments.Application.Intents;

/// <summary>The fault every unit raises that finds money taken in one step and not returned (ADR-246).</summary>
internal static class UnreturnedPayment
{
    public static string Fault(PaymentIntent intent) =>
        $"The {intent.Channel} channel took {intent.Amount} {intent.Currency} for {intent.Id} in one step as " +
        $"{intent.Reference}, and its return is not recorded.";
}
