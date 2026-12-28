using FluentValidation;

namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>A number below zero is how an attempt is stored, and no caller names one so (ADR-413).</summary>
public sealed class GetPaymentActionValidator : AbstractValidator<GetPaymentActionQuery>
{
    public GetPaymentActionValidator() => RuleFor(q => q.Sequence).GreaterThanOrEqualTo(0);
}
