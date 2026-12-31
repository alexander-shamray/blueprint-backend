extern alias WebBff;

using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Preferences;
using Notifications.Application.Rendering;
using Shouldly;
using WebBff::Notifications.Devices.V1;
using WebBff::Notifications.Preferences.V1;
using Xunit;
using DevicesClient = WebBff::Notifications.Devices.V1.Devices.DevicesClient;
using PreferencesClient = WebBff::Notifications.Preferences.V1.Preferences.PreferencesClient;

namespace Platform.Composite.Tests;

/// <summary>The cases on Notifications' devices and preferences, and whose they are (ADR-117, ADR-120,
/// ADR-231).</summary>
public sealed partial class InProcessParityTests
{
    public const string RegisterDevice = "/notifications.devices.v1.Devices/Register";
    public const string SignOutDevice = "/notifications.devices.v1.Devices/SignOut";
    public const string SignOutAllDevices = "/notifications.devices.v1.Devices/SignOutAll";
    public const string GetPreferences = "/notifications.preferences.v1.Preferences/Get";
    public const string SetPreference = "/notifications.preferences.v1.Preferences/Set";

    private const string Applied = "\"outcome\": \"APPLIED\"";

    static partial void AddNotifications(List<ParityCase> cases)
    {
        cases.Add(new(
            RegisterDevice,
            "a buyer's device is registered",
            Applied,
            (world, _, run) => RegisterAsync(world, run, run.Installation.ToString("D"), "fcm")));
        cases.Add(new(
            RegisterDevice,
            "an installation that is no GUID is the caller's error",
            "InvalidArgument: installation_id is not a GUID.",
            (world, _, run) => RegisterAsync(world, run, NotAGuid, "fcm")));
        cases.Add(new(
            RegisterDevice,
            "a platform the owner's validator refuses",
            "InvalidArgument: Platform",
            (world, _, run) => RegisterAsync(world, run, run.Installation.ToString("D"), "carrier-pigeon")));
        cases.Add(new(
            RegisterDevice,
            "a client that sends no token is refused before the owner's class",
            "Unauthenticated: ",
            (world, _, run) => world.AsBuyerAsync(
                run.Buyer,
                async bff => Shown(
                    await bff.GetRequiredService<GrpcClientFactory>()
                        .CreateClient<DevicesClient>(CompositeWorld.BareDevices)
                        .RegisterAsync(Registration(run.Installation.ToString("D"), "fcm"))))));
        cases.Add(new(
            SignOutDevice,
            "a registered device is signed out",
            Applied,
            async (world, _, run) =>
            {
                await RegisterAsync(world, run, run.Installation.ToString("D"), "apns");

                return await SignOutAsync(world, run, sequence: 2);
            }));
        cases.Add(new(
            SignOutDevice,
            "a sequence the owner's validator refuses",
            "InvalidArgument: Sequence",
            (world, _, run) => SignOutAsync(world, run, sequence: 0)));
        cases.Add(new(
            SignOutAllDevices,
            "every device of a buyer's is signed out",
            "{ }",
            async (world, _, run) =>
            {
                await RegisterAsync(world, run, run.Installation.ToString("D"), "fcm");

                return await world.AsBuyerAsync(
                    run.Buyer,
                    async bff => Shown(
                        await bff.GetRequiredService<DevicesClient>().SignOutAllAsync(new SignOutAllRequest())));
            }));
        cases.Add(new(
            GetPreferences,
            "a buyer reads the pair the deployment requires and the defaults",
            "\"source\": \"REQUIRED\"",
            (world, _, run) => world.AsBuyerAsync(
                run.Buyer,
                async bff => Shown(
                    await bff.GetRequiredService<PreferencesClient>().GetAsync(new GetPreferencesRequest())))));
        cases.Add(new(
            SetPreference,
            "a buyer opts in under the client the token names",
            Applied,
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderConfirmed, ConsentVocabulary.Push)));
        cases.Add(new(
            SetPreference,
            "a pair the deployment requires takes no preference",
            "\"outcome\": \"REQUIRED\"",
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderPlaced, ConsentVocabulary.Email)));
        cases.Add(new(
            SetPreference,
            "a topic the owner's validator refuses",
            "InvalidArgument: Topic",
            (world, _, run) => SetAsync(world, run, "weather", ConsentVocabulary.Email)));
        cases.Add(new(
            SetPreference,
            "a version that is no GUID is the caller's error",
            "InvalidArgument: read_version is not a GUID.",
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderConfirmed, ConsentVocabulary.Push, NotAGuid)));
    }

    [Fact]
    public async Task A_client_that_sends_no_token_is_refused_in_process_and_writes_nothing()
    {
        Guid buyer = Guid.CreateVersion7();
        RegisterRequest request = Registration(Guid.CreateVersion7().ToString("D"), "fcm");

        RpcException refused = await Should.ThrowAsync<RpcException>(() => world.AsBuyerAsync(
            buyer,
            async bff =>
                await bff.GetRequiredService<GrpcClientFactory>()
                    .CreateClient<DevicesClient>(CompositeWorld.BareDevices)
                    .RegisterAsync(request)));

        // Notifications' own [Authorize], which the calling host's authenticated buyer does not satisfy (ADR-231).
        refused.StatusCode.ShouldBe(StatusCode.Unauthenticated);

        (await world.AnyAsync(
            "Notifications",
            "SELECT 1 FROM notifications.DeviceInstallations WHERE InstallationId = @p0",
            Guid.Parse(request.InstallationId))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_device_registered_in_process_belongs_to_the_subject_of_the_token_the_bff_forwarded()
    {
        Run run = new(Guid.CreateVersion7(), Guid.CreateVersion7());

        (await RegisterAsync(world, run, run.Installation.ToString("D"), "fcm")).ShouldContain(Applied);

        (await world.AnyAsync(
            "Notifications",
            "SELECT 1 FROM notifications.DeviceInstallations WHERE InstallationId = @p0 AND SubjectId = @p1",
            run.Installation,
            run.Buyer)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_buyers_request_at_the_gateway_is_answered_in_process_as_that_buyer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid buyer = Guid.CreateVersion7();
        using HttpClient edge = world.Edge(buyer, "orders:write");
        IReadOnlyDictionary<(string Route, string Method), long> before = world.Counts.Snapshot();

        Uri preferences = new("/bff/v1/notification-preferences", UriKind.Relative);
        using HttpResponseMessage read = await edge.GetAsync(preferences, ct);

        read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(ct));
        Since(before, InProcessGrpc.InProcessRoute, GetPreferences).ShouldBe(1);
        Since(before, InProcessGrpc.WireRoute, GetPreferences).ShouldBe(0);
    }

    private static Task<string> RegisterAsync(CompositeWorld world, Run run, string installation, string platform) =>
        world.AsBuyerAsync(
            run.Buyer,
            async bff => Shown(
                await bff.GetRequiredService<DevicesClient>().RegisterAsync(Registration(installation, platform))));

    private static Task<string> SignOutAsync(CompositeWorld world, Run run, long sequence) =>
        world.AsBuyerAsync(
            run.Buyer,
            async bff => Shown(
                await bff.GetRequiredService<DevicesClient>().SignOutAsync(
                    new SignOutRequest { InstallationId = run.Installation.ToString("D"), Sequence = sequence })));

    private static RegisterRequest Registration(string installation, string platform) =>
        new()
        {
            InstallationId = installation,
            Platform = platform,
            AppId = "com.example.shop",
            Token = Guid.CreateVersion7().ToString("N"),
            Sequence = 1,
            Key = ByteString.CopyFrom(new byte[32])
        };

    private static Task<string> SetAsync(
        CompositeWorld world,
        Run run,
        string topic,
        string channel,
        string version = "") =>
        world.AsBuyerAsync(
            run.Buyer,
            async bff =>
            {
                SetPreferenceReply reply = await bff.GetRequiredService<PreferencesClient>().SetAsync(
                    new SetPreferenceRequest
                    {
                        Topic = topic,
                        Channel = channel,
                        OptedIn = true,
                        ReadVersion = version
                    });

                // The two fields the owner mints a write, which no two writes share.
                if (reply.Preference is { } written)
                {
                    written.Version.ShouldNotBeEmpty();
                    written.Version = "";
                    written.SetAt = null;
                }

                return Shown(reply);
            });
}
