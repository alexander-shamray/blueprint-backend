// Removed with: Notifications
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;
using Web.Bff.Devices;

namespace Web.Bff.Tests;

/// <summary>The stub of Notifications, and the apps a registration is checked against.</summary>
public partial class BffFactory
{
    /// <summary>The app the fixture's deployment pushes to on FCM (ADR-117).</summary>
    public const string FcmApp = "com.example.shop";

    /// <summary>The app the fixture's deployment pushes to on APNs.</summary>
    public const string ApnsApp = "com.example.shop.ios";

    public Uri? NotificationsAddress { get; set; }

    static partial void AddNotificationsSettings(List<KeyValuePair<string, string?>> settings) =>
        settings.AddRange(
        [
            new($"{PushOptions.SectionName}:Apps:0:AppId", FcmApp),
            new($"{PushOptions.SectionName}:Apps:0:Platform", "fcm"),
            new($"{PushOptions.SectionName}:Apps:1:AppId", ApnsApp),
            new($"{PushOptions.SectionName}:Apps:1:Platform", "apns")
        ]);

    partial void PointAtNotifications(IServiceCollection services, ref bool stubbed)
    {
        if (NotificationsAddress is not { } address)
            return;

        foreach (string client in new[] { NotificationsHop.ClientName, NotificationsHop.PreferencesClientName })
            services.Configure<GrpcClientFactoryOptions>(client, o => o.Address = address);

        stubbed = true;
    }
}
