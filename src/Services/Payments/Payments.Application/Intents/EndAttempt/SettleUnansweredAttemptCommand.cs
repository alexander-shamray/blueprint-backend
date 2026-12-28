using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Says an ended attempt has ended, once its provider was read and holds nothing under its key.</summary>
/// <remarks>Changes nothing until <see cref="PaymentIntent.StartInFlight"/> has passed since the end.</remarks>
/// <param name="Voided">The payment the provider holds voided under that key, recorded as the one undone; null where
/// it holds none.</param>
public sealed record SettleUnansweredAttemptCommand(PaymentIntentId Payment, string? Voided = null)
    : ICommand<Result>;
