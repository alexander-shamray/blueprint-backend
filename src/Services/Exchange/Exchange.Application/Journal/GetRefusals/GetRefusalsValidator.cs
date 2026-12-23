using Exchange.Application.Flows;
using FluentValidation;

namespace Exchange.Application.Journal.GetRefusals;

public sealed class GetRefusalsValidator : AbstractValidator<GetRefusalsQuery>
{
    public GetRefusalsValidator() =>
        RuleFor(q => q.Flow)
            .Must(flow => flow is null || FlowNames.IsName(flow))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", FlowNames.All)}.");
}
