using Payments.Domain.Intents;

namespace Payments.Application.Tests;

/// <summary>Arranges ADR-246's status, which rows still hold and nothing enters any more (ADR-387).</summary>
internal static class UnreturnedIntents
{
    public static bool MarkUnreturned(this PaymentIntent intent, string reference)
    {
        Set(intent, nameof(PaymentIntent.Status), PaymentIntentStatus.Unreturned);
        Set(intent, nameof(PaymentIntent.Reference), reference);
        intent.StopChecking();
        return true;
    }

    // As EF Core materialises such a row: through the private setter.
    private static void Set(PaymentIntent intent, string property, object value) =>
        typeof(PaymentIntent).GetProperty(property)!.SetValue(intent, value);
}
