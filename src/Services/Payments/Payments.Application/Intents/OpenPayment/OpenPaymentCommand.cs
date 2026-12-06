using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Intents.OpenPayment;

/// <summary>The first unit of an authorisation: commits the pending intent and says what to ask the provider.</summary>
public sealed record OpenPaymentCommand(Guid OrderId, decimal Amount, string Currency)
    : ICommand<Result<OpenedPayment>>;

/// <summary>What the first unit left to do: a <see cref="Start"/> on <see cref="Channel"/>, or nothing.</summary>
/// <param name="Cancelled">The <see cref="Start"/> is for a cancelled intent, issued to be undone (ADR-253).</param>
public sealed record OpenedPayment(string Channel, StartRequest? Start, bool Cancelled);
