using FluentValidation;

namespace Notifications.Application.Devices.SignOutAllDevices;

/// <summary>No empty subject, as a sign-out of one device has it.</summary>
public sealed class SignOutAllDevicesValidator : AbstractValidator<SignOutAllDevicesCommand>
{
    public SignOutAllDevicesValidator() => RuleFor(c => c.SubjectId).NotEqual(Guid.Empty);
}
