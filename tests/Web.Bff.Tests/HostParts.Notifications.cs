// Removed with: Notifications
namespace Web.Bff.Tests;

internal sealed partial class HostParts
{
    static partial void AddNotifications(HostParts parts)
    {
        parts.Writes.AddRange(["DeleteDevice", "DeleteDevices", "PutDevice", "PutNotificationPreference"]);
        parts.Reads.Add("GetNotificationPreferences");
        parts.Clients.AddRange(["DevicesClient", "PreferencesClient"]);
        parts.Hops.AddRange(
            [NotificationsHop.ResilienceOptionsName, NotificationsHop.PreferencesResilienceOptionsName]);
    }
}
