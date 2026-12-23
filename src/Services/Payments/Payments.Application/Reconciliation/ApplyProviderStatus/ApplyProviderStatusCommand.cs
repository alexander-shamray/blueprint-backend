using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Reconciliation.ApplyProviderStatus;

/// <summary>The unit of work of a reconciliation: applies what the provider answered when asked (ADR-252).</summary>
/// <param name="Reference">What the provider was asked about, which the intent must still hold.</param>
/// <param name="Answer">Null where the provider holds no payment under the reference.</param>
public sealed record ApplyProviderStatusCommand(
    PaymentIntentId Payment,
    string Reference,
    ProviderPayment? Answer,
    bool Closing)
    : ICommand<Result<string>>;
