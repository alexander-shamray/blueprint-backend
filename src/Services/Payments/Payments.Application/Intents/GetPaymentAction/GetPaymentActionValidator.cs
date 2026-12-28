using FluentValidation;

namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>A number below zero is how an attempt is stored and names no payment to a caller (§10.5).</summary>
public sealed class GetPaymentActionValidator : AbstractValidator<GetPaymentActionQuery>
{
    public GetPaymentActionValidator() => RuleFor(q => q.Sequence).GreaterThanOrEqualTo(0);
}
