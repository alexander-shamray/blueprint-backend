using Common.Application;
using FluentValidation;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Application.ErasureRequests.AmendResponders;

/// <summary>The shape of an amendment; whether the request's set can take it is the aggregate's to say.</summary>
public sealed class AmendErasureRespondersValidator : AbstractValidator<AmendErasureRespondersCommand>
{
    public AmendErasureRespondersValidator()
    {
        // Guid.Empty would be one key for all of a caller's amendments (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Add).NotNull();
        RuleFor(x => x.Remove).NotNull();

        // A null element is refused before the name check, which would dereference it for a 500 rather than this
        // 400 (§6.4); Must, unlike a child validator, is handed the null.
        this.RuleForList(
            x => x.Add,
            ErasureRequest.MaxResponders,
            $"An amendment adds at most {ErasureRequest.MaxResponders} holders.",
            each: name => name
                .Cascade(CascadeMode.Stop)
                .NotNull()
                .Must(ErasureRequest.IsResponderName)
                .WithMessage("Each name added is a holder's name."));
        this.RuleForList(
            x => x.Remove,
            ErasureRequest.MaxResponders,
            $"An amendment removes at most {ErasureRequest.MaxResponders} holders.",
            each: name => name
                .Cascade(CascadeMode.Stop)
                .NotNull()
                .Must(ErasureRequest.IsResponderName)
                .WithMessage("Each name removed is a holder's name."));
        RuleFor(x => x.Reason)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .MaximumLength(ErasureRequest.MaxReasonLength)
            .Must(BeVisibleText)
            .WithMessage("The reason holds no control, format or separator character.");
    }

    // The reason is the audit trail's, read wherever an amendment is shown or logged, so a line break or a
    // bidirectional override could forge or hide part of it: the categories ThirdPartyText refuses (ADR-084).
    private static bool BeVisibleText(string reason) => ThirdPartyText.Recordable(reason, int.MaxValue);
}
