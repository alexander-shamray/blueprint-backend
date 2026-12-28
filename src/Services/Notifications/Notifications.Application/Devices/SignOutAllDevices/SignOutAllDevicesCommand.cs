using Common.Application;

namespace Notifications.Application.Devices.SignOutAllDevices;

/// <summary>A customer's sign-out of every device they registered, naming none of them (ADR-427).</summary>
/// <remarks>The subject is null for a caller whose subject is not a GUID, who owns no row (§11.4).</remarks>
public sealed record SignOutAllDevicesCommand(Guid? SubjectId) : ICommand<Result>;
