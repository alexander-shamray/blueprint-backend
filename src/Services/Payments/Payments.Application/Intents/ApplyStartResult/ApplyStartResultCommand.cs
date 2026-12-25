using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.ApplyStartResult;

/// <summary>The second unit of an authorisation: records what the provider answered to Start.</summary>
public sealed record ApplyStartResultCommand(PaymentIntentId Payment, StartResult Answer)
    : ICommand<Result>;
