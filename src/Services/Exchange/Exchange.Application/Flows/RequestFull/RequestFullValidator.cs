using FluentValidation;

namespace Exchange.Application.Flows.RequestFull;

public sealed class RequestFullValidator : AbstractValidator<RequestFullCommand>
{
    public RequestFullValidator() =>
        RuleFor(c => c.Flow)
            .Must(flow => flow is null || FlowNames.IsName(flow))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", FlowNames.All)}.");
}
