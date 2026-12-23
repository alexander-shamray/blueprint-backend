using FluentValidation;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>§6.3's validation for the operator's route; the bus's mapper applies the same rules (§9.8).</summary>
public sealed class RefundPaymentValidator : AbstractValidator<RefundPaymentCommand>
{
    public RefundPaymentValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.RefundId).NotEmpty();
        RuleFor(c => c.Sequence).GreaterThanOrEqualTo(0);
        RuleFor(c => c.Currency)
            .Must(RefundPaymentRules.IsCurrency)
            .WithMessage("A currency is three upper-case letters.");

        // Only once the currency holds, whose minor units the amount is stated in (ADR-067).
        RuleFor(c => c.Amount)
            .Must((command, amount) => RefundPaymentRules.IsAmount(amount, command.Currency))
            .When(c => RefundPaymentRules.IsCurrency(c.Currency))
            .WithMessage("An amount is above nothing and whole in its currency's minor units.");
        RuleFor(c => c.Lines)
            .Must((command, lines) => RefundPaymentRules.AreLines(lines, command.Amount, command.Currency))
            .When(c => RefundPaymentRules.IsCurrency(c.Currency))
            .WithMessage("Lines are an order's, each once with a quantity, and come to no more than the refund.");
        RuleFor(c => c.Reason)
            .Must(RefundPaymentRules.IsReason)
            .WithMessage("A reason is a short printable code.");
    }
}
