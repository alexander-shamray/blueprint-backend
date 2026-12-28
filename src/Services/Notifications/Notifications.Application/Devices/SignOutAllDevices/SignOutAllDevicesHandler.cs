using Common.Application;

namespace Notifications.Application.Devices.SignOutAllDevices;

/// <summary>Clears the caller's rows in one statement; a repeat clears what was registered since (ADR-427).</summary>
public sealed class SignOutAllDevicesHandler(IDeviceStore store, TimeProvider clock)
    : ICommandHandler<SignOutAllDevicesCommand, Result>
{
    public async Task<Result> HandleAsync(SignOutAllDevicesCommand command, CancellationToken ct)
    {
        if (command.SubjectId is { } subject)
            await store.SignOutAllAsync(subject, clock.GetUtcNow(), ct);

        return Result.Success();
    }
}
