using Common.Application;

namespace Notifications.Application.Devices.SignOutDevice;

/// <summary>An app's sign-out, naming its row by installation so no token travels in a URL (ADR-117).</summary>
/// <remarks>The subject is null for a caller whose subject is not a GUID, who owns no row (§11.4).</remarks>
public sealed record SignOutDeviceCommand(Guid? SubjectId, Guid InstallationId, long Sequence)
    : ICommand<Result<DeviceWrite>>;
