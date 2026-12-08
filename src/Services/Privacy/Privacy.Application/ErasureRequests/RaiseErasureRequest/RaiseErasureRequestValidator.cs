using FluentValidation;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests.RaiseErasureRequest;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class RaiseErasureRequestValidator : AbstractValidator<RaiseErasureRequestCommand>
{
    private static readonly HashSet<string> Kinds = new(Enum.GetNames<SubjectKind>(), StringComparer.Ordinal);

    public RaiseErasureRequestValidator()
    {
        RuleFor(x => x.SubjectId).NotEmpty();

        // By name, as the column holds it (§7.2); an enum member would take a number as well.
        RuleFor(x => x.SubjectKind)
            .Must(kind => kind is null || Kinds.Contains(kind))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", Kinds)}.");
    }
}
