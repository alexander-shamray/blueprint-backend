extern alias WebBff;

using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Notifications.Application.Preferences;
using Notifications.Application.Rendering;
using Shipping.Application.Addresses;
using Shipping.Domain.Shipments;
using Shouldly;
using WebBff::Catalog.Pricing.V1;
using WebBff::Inventory.Stock.V1;
using WebBff::Notifications.Devices.V1;
using WebBff::Notifications.Preferences.V1;
using WebBff::Ordering.Purchases.V1;
using WebBff::Web.Bff;
using WebBff::Web.Bff.Assistant;
using Xunit;
using DevicesClient = WebBff::Notifications.Devices.V1.Devices.DevicesClient;
using PreferencesClient = WebBff::Notifications.Preferences.V1.Preferences.PreferencesClient;
using PricingClient = WebBff::Catalog.Pricing.V1.Pricing.PricingClient;
using RegularPurchasesClient = WebBff::Ordering.Purchases.V1.RegularPurchases.RegularPurchasesClient;
using StockClient = WebBff::Inventory.Stock.V1.Stock.StockClient;

namespace Platform.Composite.Tests;

/// <summary>ADR-227's promise held method by method: a call the running composite host answers in process ends
/// for its real caller's client as the same call does over the wire.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed class InProcessParityTests(CompositeWorld world)
{
    public const string GetPrices = "/catalog.pricing.v1.Pricing/GetPrices";
    public const string SearchPrices = "/catalog.pricing.v1.Pricing/SearchPrices";
    public const string GetAvailability = "/inventory.stock.v1.Stock/GetAvailability";
    public const string RegisterDevice = "/notifications.devices.v1.Devices/Register";
    public const string SignOutDevice = "/notifications.devices.v1.Devices/SignOut";
    public const string SignOutAllDevices = "/notifications.devices.v1.Devices/SignOutAll";
    public const string GetPreferences = "/notifications.preferences.v1.Preferences/Get";
    public const string SetPreference = "/notifications.preferences.v1.Preferences/Set";
    public const string GetDeliveryAddress = "/ordering.delivery.v1.DeliveryAddresses/Get";
    public const string GetRegularPurchases = "/ordering.purchases.v1.RegularPurchases/Get";

    private const string NotAGuid = "not-a-guid";
    private const string Applied = "\"outcome\": \"APPLIED\"";

    /// <summary>Every case, by the method it calls: the list a gRPC method added to any host has to join.</summary>
    private static readonly ParityCase[] Parity =
    [
        new(
            GetPrices,
            "a product on sale is priced",
            "Walnut desk lamp",
            (world, seed, _) => PricesAsync(world, seed.Currency, seed.Product)),
        new(
            GetPrices,
            "an id that is no GUID is the caller's error",
            "InvalidArgument: product_id[0] is not a GUID.",
            (world, seed, _) => PricesAsync(world, seed.Currency, NotAGuid)),
        new(
            GetPrices,
            "a currency the owner's validator refuses",
            "InvalidArgument: Currency",
            (world, seed, _) => PricesAsync(world, "EURO", seed.Product)),

        new(
            SearchPrices,
            "a word of a name finds the product, priced",
            "Walnut desk lamp",
            (world, seed, _) => SearchAsync(world, seed.Currency, "walnut")),
        new(
            SearchPrices,
            "a word no product carries finds nothing",
            "SearchPricesReply { }",
            (world, seed, _) => SearchAsync(world, seed.Currency, "zzyzx")),
        new(
            SearchPrices,
            "a search the owner's validator refuses",
            "InvalidArgument: Search",
            (world, seed, _) => SearchAsync(world, seed.Currency, "")),

        new(
            GetAvailability,
            "a stocked product is available",
            "\"inStock\": true",
            (world, seed, _) => AvailabilityAsync(world, seed.Product)),
        new(
            GetAvailability,
            "an id that is no GUID is the caller's error",
            "InvalidArgument: product_id[0] is not a GUID.",
            (world, _, _) => AvailabilityAsync(world, NotAGuid)),
        new(
            GetAvailability,
            "more ids than the owner's validator allows",
            "InvalidArgument: ProductIds",
            (world, _, _) => AvailabilityAsync(
                world,
                [.. Enumerable.Range(0, 101).Select(_ => (object)Guid.CreateVersion7())])),

        new(
            RegisterDevice,
            "a buyer's device is registered",
            Applied,
            (world, _, run) => RegisterAsync(world, run, run.Installation.ToString("D"), "fcm")),
        new(
            RegisterDevice,
            "an installation that is no GUID is the caller's error",
            "InvalidArgument: installation_id is not a GUID.",
            (world, _, run) => RegisterAsync(world, run, NotAGuid, "fcm")),
        new(
            RegisterDevice,
            "a platform the owner's validator refuses",
            "InvalidArgument: Platform",
            (world, _, run) => RegisterAsync(world, run, run.Installation.ToString("D"), "carrier-pigeon")),

        new(
            RegisterDevice,
            "a client that sends no token is refused before the owner's class",
            "Unauthenticated: ",
            (world, _, run) => world.AsBuyerAsync(
                run.Buyer,
                async bff => Shown(
                    await bff.GetRequiredService<GrpcClientFactory>()
                        .CreateClient<DevicesClient>(CompositeWorld.BareDevices)
                        .RegisterAsync(Registration(run.Installation.ToString("D"), "fcm"))))),

        new(
            SignOutDevice,
            "a registered device is signed out",
            Applied,
            async (world, _, run) =>
            {
                await RegisterAsync(world, run, run.Installation.ToString("D"), "apns");

                return await SignOutAsync(world, run, sequence: 2);
            }),
        new(
            SignOutDevice,
            "a sequence the owner's validator refuses",
            "InvalidArgument: Sequence",
            (world, _, run) => SignOutAsync(world, run, sequence: 0)),

        new(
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
            }),

        new(
            GetPreferences,
            "a buyer reads the pair the deployment requires and the defaults",
            "\"source\": \"REQUIRED\"",
            (world, _, run) => world.AsBuyerAsync(
                run.Buyer,
                async bff => Shown(
                    await bff.GetRequiredService<PreferencesClient>().GetAsync(new GetPreferencesRequest())))),

        new(
            SetPreference,
            "a buyer opts in under the client the token names",
            Applied,
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderConfirmed, ConsentVocabulary.Push)),
        new(
            SetPreference,
            "a pair the deployment requires takes no preference",
            "\"outcome\": \"REQUIRED\"",
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderPlaced, ConsentVocabulary.Email)),
        new(
            SetPreference,
            "a topic the owner's validator refuses",
            "InvalidArgument: Topic",
            (world, _, run) => SetAsync(world, run, "weather", ConsentVocabulary.Email)),
        new(
            SetPreference,
            "a version that is no GUID is the caller's error",
            "InvalidArgument: read_version is not a GUID.",
            (world, _, run) => SetAsync(world, run, TemplateKeys.OrderConfirmed, ConsentVocabulary.Push, NotAGuid)),

        new(
            GetDeliveryAddress,
            "a placed order's address is read by the service account the realm gave the permission",
            "1 Test Street",
            (world, seed, _) => AddressAsync(world, seed.Order)),
        new(
            GetDeliveryAddress,
            "a service account the realm gave no permission is refused by the owner's policy",
            "PermissionDenied: ",
            async (world, seed, _) =>
            {
                CompositeWorld.Grant("shipping-worker");
                try
                {
                    return await AddressAsync(world, seed.Order);
                }
                catch (AddressSourceRefusedException refused) when (refused.InnerException is RpcException ended)
                {
                    return $"{ended.StatusCode}: {ended.Status.Detail}";
                }
                finally
                {
                    CompositeWorld.Grant("shipping-worker", CompositeWorld.DeliveryAddress);
                }
            }),
        new(
            GetDeliveryAddress,
            "an order that does not exist is not found",
            nameof(AddressLookup.NoSuchOrder),
            (world, _, _) => AddressAsync(world, Guid.CreateVersion7())),

        new(
            GetRegularPurchases,
            "a buyer's turn reads the buyer's own profile",
            "\"recorded\": true",
            (world, _, run) => RegularPurchasesAsync(world, run, "orders:write")),
        new(
            GetRegularPurchases,
            "a turn whose token lacks the permission is refused by the owner's policy",
            "PermissionDenied: ",
            (world, _, run) => RegularPurchasesAsync(world, run))
    ];

    public static TheoryData<string, string> Cases
    {
        get
        {
            TheoryData<string, string> cases = [];
            foreach (ParityCase parity in Parity)
                cases.Add(parity.Method, parity.Name);

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_call_answered_in_process_ends_as_the_same_call_does_over_the_wire(string method, string name)
    {
        ParityCase parity = Parity.Single(each => each.Method == method && each.Name == name);
        Seed seed = await world.SeededAsync();

        string inProcess = await EndingAsync(parity, seed, InProcessGrpc.InProcessRoute);
        string wire = await EndingAsync(parity, seed, InProcessGrpc.WireRoute);

        inProcess.ShouldContain(parity.Ends);
        inProcess.ShouldBe(wire);
    }

    [Fact]
    public void Every_gRPC_method_a_host_maps_is_answered_in_process_and_has_a_parity_case()
    {
        IReadOnlyDictionary<string, InProcessMethod> mapped = world.Composite.Grpc.Methods;
        mapped.ShouldNotBeEmpty();

        string[] unanswered =
        [
            .. mapped.Values
                .Where(method => !method.Answerable)
                .Select(method => $"{method.FullName} ({method.Method.Type}, mapped by {method.Host})")
        ];
        unanswered.ShouldBeEmpty(
            $"{string.Join(", ", unanswered)}: a method a host maps that the composite host sends over the wire, " +
            "because InProcessMethod answers a unary method alone (ADR-227). Teach it the method's shape, with a " +
            "case here that compares it with the wire.");

        string[] uncovered = [.. mapped.Keys.Except(Parity.Select(parity => parity.Method)).Order()];
        uncovered.ShouldBeEmpty(
            $"{string.Join(", ", uncovered)}: a gRPC method a host maps with no case in " +
            $"{nameof(InProcessParityTests)}.{nameof(Parity)}. The composite host answers it in process " +
            "(ADR-227), so add a case that drives its real caller's client and is compared with the wire.");

        string[] stale = [.. Parity.Select(parity => parity.Method).Distinct().Except(mapped.Keys)];
        stale.ShouldBeEmpty($"{string.Join(", ", stale)}: a parity case for a method no host maps any longer.");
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

    private async Task<string> EndingAsync(ParityCase parity, Seed seed, string route)
    {
        IReadOnlyDictionary<(string Route, string Method), long> before = world.Counts.Snapshot();
        world.InProcess = route == InProcessGrpc.InProcessRoute;
        try
        {
            string ending;
            try
            {
                ending = await parity.Call(world, seed, new Run(Guid.CreateVersion7(), Guid.CreateVersion7()));
            }
            catch (RpcException ended)
            {
                ending = $"{ended.StatusCode}: {ended.Status.Detail}";
            }

            string other = route == InProcessGrpc.InProcessRoute
                ? InProcessGrpc.WireRoute
                : InProcessGrpc.InProcessRoute;

            Since(before, route, parity.Method).ShouldBeGreaterThan(0, $"'{parity.Name}' never called {parity.Method}");
            Since(before, other, parity.Method).ShouldBe(0);

            return ending;
        }
        finally
        {
            world.InProcess = true;
        }
    }

    private long Since(IReadOnlyDictionary<(string Route, string Method), long> before, string route, string method) =>
        world.Counts.Snapshot().GetValueOrDefault((route, method)) - before.GetValueOrDefault((route, method));

    private static async Task<string> PricesAsync(CompositeWorld world, string currency, params object[] products)
    {
        GetPricesRequest request = new() { Currency = currency };
        request.ProductId.AddRange(products.Select(product => product.ToString()));

        return Shown(await BffClient<PricingClient>(world, PricingHop.ClientName).GetPricesAsync(request));
    }

    private static async Task<string> SearchAsync(CompositeWorld world, string currency, string query)
    {
        SearchPricesRequest request = new() { Query = query, Currency = currency, Limit = 10 };

        return Shown(await BffClient<PricingClient>(world, PricingHop.ClientName).SearchPricesAsync(request));
    }

    private static async Task<string> AvailabilityAsync(CompositeWorld world, params object[] products)
    {
        GetAvailabilityRequest request = new();
        request.ProductId.AddRange(products.Select(product => product.ToString()));

        return Shown(await BffClient<StockClient>(world, StockHop.ClientName).GetAvailabilityAsync(request));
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

    // Inside no request, as a turn is by the time its tool is called (ADR-365).
    private static async Task<string> RegularPurchasesAsync(
        CompositeWorld world,
        Run run,
        params string[] permissions) =>
        Shown(await world.Composite.Hosts["web-bff"].Services.GetRequiredService<TurnCredential>().Under(
            CompositeWorld.BuyerToken(run.Buyer, permissions),
            () => BffClient<RegularPurchasesClient>(world, RegularPurchasesHop.ClientName)
                .GetAsync(new GetRegularPurchasesRequest())
                .ResponseAsync));

    // Shipping's own port over its client, which is the only caller the read has (ADR-052).
    private static async Task<string> AddressAsync(CompositeWorld world, Guid order)
    {
        await using AsyncServiceScope scope = world.Composite.Hosts["shipping-worker"].Services.CreateAsyncScope();
        AddressLookup lookup = await scope.ServiceProvider
            .GetRequiredService<IDeliveryAddressSource>()
            .GetAsync(new OrderId(order), TestContext.Current.CancellationToken);

        return lookup.ToString();
    }

    private static TClient BffClient<TClient>(CompositeWorld world, string name)
        where TClient : class =>
        world.Composite.Hosts["web-bff"].Services.GetRequiredService<GrpcClientFactory>().CreateClient<TClient>(name);

    private static string Shown(IMessage reply) => $"{reply.Descriptor.FullName} {JsonFormatter.Default.Format(reply)}";

    /// <summary>What one side of a case owns alone, so a write on one side is not the other's repeat.</summary>
    private sealed record Run(Guid Buyer, Guid Installation);

    /// <summary>A call by its real caller, and a part of the ending both routes are expected to give it.</summary>
    private sealed record ParityCase(
        string Method,
        string Name,
        string Ends,
        Func<CompositeWorld, Seed, Run, Task<string>> Call);
}
