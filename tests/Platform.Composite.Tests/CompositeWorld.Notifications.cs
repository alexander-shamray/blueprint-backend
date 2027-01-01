using System.Globalization;
using System.Text.Json.Nodes;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Notifications.TestSupport;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;

namespace Platform.Composite.Tests;

/// <summary>What Notifications reads that no Compose unit gives it here, and the relay its notices leave by.</summary>
public sealed partial class CompositeWorld
{
    /// <summary>A client of the BFF's to Notifications with no credential handler, which sends no token.</summary>
    public const string BareDevices = "notifications-devices-bare";

    private WireMockServer? _contacts;

    /// <summary>The relay every notice leaves by.</summary>
    public Mailpit Relay { get; } = Mailpit.Plain();

    /// <summary>Keycloak answering one user, with the mailbox the notices go to (ADR-052).</summary>
    public void ContactAnswers(Guid customer, string email)
    {
        JsonObject user = new()
        {
            ["id"] = customer.ToString("D"),
            ["username"] = $"customer-{customer:N}",
            ["firstName"] = "Aigerim",
            ["enabled"] = true,
            ["email"] = email,
            ["emailVerified"] = true,
            ["attributes"] = new JsonObject { ["locale"] = new JsonArray("en") }
        };

        _contacts!
            .Given(Request.Create().WithPath(ServiceFixture.UserPath(customer)).UsingGet())
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody(user.ToJsonString()));
    }

    // The address the defaults file gives the BFF's device client, under a name no handler was added to.
    static partial void AddBareDevices(IServiceCollection services) =>
        services
            .AddOptions<GrpcClientFactoryOptions>(BareDevices)
            .Configure<IConfiguration>((bare, own) =>
            {
                if (own["GrpcClients:notifications-devices:Address"] is { } address)
                    bare.Address = new Uri(address);
            });

    static partial void SecondIsNotifications(ref string host) => host = "notifications-api";

    partial void AddNotificationsPeers(List<(Func<CancellationToken, Task> Start, IAsyncDisposable Peer)> peers) =>
        peers.Add((Relay.StartAsync, Relay));

    partial void AddNotifications(List<(string Host, string Key, string Value)> settings)
    {
        // Loopback, not every interface, which a workstation firewall stops to ask about.
        if (_contacts is null)
        {
            _contacts = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
            _simulators[nameof(Notifications)] = _contacts;
        }

        settings.Add(("notifications-api", "Jurisdiction:Required:0", "order-placed/email"));

        const string worker = "notifications-worker";
        settings.Add((worker, "Mail:Host", Relay.Host));
        settings.Add((worker, "Mail:Port", Relay.Port.ToString(CultureInfo.InvariantCulture)));
        settings.Add((worker, "Mail:From", NotificationsWorkerFactory.LocalFrom));
        settings.Add((worker, "Mail:Security", "None"));
        settings.Add((worker, "ContactSource:BaseUrl", _contacts.Urls[0] + "/"));
        settings.Add((worker, "ContactSource:Realm", NotificationsWorkerFactory.LocalRealm));
        settings.Add((worker, "Jurisdiction:Languages:0", "en"));
        settings.Add((worker, "Jurisdiction:TimeZone", NotificationsWorkerFactory.InventedTimeZone));
        settings.Add((worker, "Jurisdiction:LogRetention", NotificationsWorkerFactory.InventedLogRetention));
        settings.Add((worker, "Jurisdiction:ContactRetention", NotificationsWorkerFactory.InventedContactRetention));
        settings.Add((worker, "Jurisdiction:OrderRetention", NotificationsWorkerFactory.InventedOrderRetention));
        settings.Add((worker, "Jurisdiction:ConsentRetention", NotificationsWorkerFactory.InventedConsentRetention));
        settings.Add((worker, "Delivery:GiveUpAge", NotificationsWorkerFactory.InventedGiveUpAge));
    }
}
