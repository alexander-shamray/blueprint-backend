using Common.Application;
using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Says an ended attempt has ended, once its provider was read and holds nothing under its key.</summary>
/// <remarks>Changes nothing until <see cref="PaymentOrderRecord.StartInFlight"/> has passed since the end.</remarks>
public sealed record SettleUnansweredAttemptCommand(PaymentIntentId Payment) : ICommand<Result>;
