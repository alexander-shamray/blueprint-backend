using FluentValidation;

namespace Notifications.Application.Devices.SignOutDevice;

/// <summary>ADR-117's shape checks on a sign-out: an installation, a positive sequence, and no empty subject.</summary>
public sealed class SignOutDeviceValidator : AbstractValidator<SignOutDeviceCommand>
{
    public SignOutDeviceValidator()
    {
        RuleFor(c => c.SubjectId).NotEmpty().When(c => c.SubjectId is not null);
        RuleFor(c => c.InstallationId).NotEmpty();
        RuleFor(c => c.Sequence).GreaterThan(0);
    }
}
