extern alias WebBff;

using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using WebBff::Catalog.Pricing.V1;
using WebBff::Web.Bff;
using Xunit;
using PricingClient = WebBff::Catalog.Pricing.V1.Pricing.PricingClient;

namespace Platform.Composite.Tests;

/// <summary>ADR-227's promise held method by method: a call the running composite host answers in process ends
/// for its real caller's client as the same call does over the wire.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed partial class InProcessParityTests(CompositeWorld world)
{
    public const string GetPrices = "/catalog.pricing.v1.Pricing/GetPrices";
    public const string SearchPrices = "/catalog.pricing.v1.Pricing/SearchPrices";
    public const string GetDeliveryAddress = "/ordering.delivery.v1.DeliveryAddresses/Get";

    private const string NotAGuid = "not-a-guid";

    /// <summary>Every case, by the method it calls: the list a gRPC method added to any host has to join.</summary>
    private static readonly List<ParityCase> Parity = WithOwned(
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
            (world, seed, _) => SearchAsync(world, seed.Currency, ""))
    ]);

    // Each implemented in the file named after its service, which tools/remove-service deletes with it (ADR-439).
    static partial void AddInventory(List<ParityCase> cases);

    static partial void AddNotifications(List<ParityCase> cases);

    static partial void AddOrdering(List<ParityCase> cases);

    static partial void AddShipping(List<ParityCase> cases);

    private static List<ParityCase> WithOwned(List<ParityCase> cases)
    {
        AddInventory(cases);
        AddNotifications(cases);
        AddOrdering(cases);
        AddShipping(cases);

        return cases;
    }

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

        // The address read has one caller (ADR-052), so a tree without that host has no client to compare.
        string[] uncalled = HostTable.All.Any(row => row.Key == "shipping-worker") ? [] : [GetDeliveryAddress];
        string[] uncovered = [.. mapped.Keys.Except(Parity.Select(parity => parity.Method)).Except(uncalled).Order()];
        uncovered.ShouldBeEmpty(
            $"{string.Join(", ", uncovered)}: a gRPC method a host maps with no case in " +
            $"{nameof(InProcessParityTests)}.{nameof(Parity)}. The composite host answers it in process " +
            "(ADR-227), so add a case that drives its real caller's client and is compared with the wire.");

        string[] stale = [.. Parity.Select(parity => parity.Method).Distinct().Except(mapped.Keys)];
        stale.ShouldBeEmpty($"{string.Join(", ", stale)}: a parity case for a method no host maps any longer.");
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
