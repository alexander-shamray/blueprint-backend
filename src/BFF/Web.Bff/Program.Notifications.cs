// Removed with: Notifications
using Web.Bff.Devices;
using Web.Bff.Endpoints;
using Web.Bff.Preferences;

// One hop to Notifications a route, under the caller's token rather than this host's (ADR-117).
public partial class Program
{
    static partial void AddNotifications(IServiceCollection services)
    {
        services.AddDeviceRegistration();        // E.6.13
        services.AddNotificationPreferences();   // E.6.14 — ADR-120's journal
    }

    static partial void MapNotifications(WebApplication app)
    {
        app.MapDeviceEndpoints();
        app.MapPreferenceEndpoints();
    }
}
