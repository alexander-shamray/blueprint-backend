using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Common.Infrastructure.Identity;
using Common.Infrastructure.Redis;
using Common.Infrastructure.Transport;
using Common.TestSupport;
using Common.Web;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Images;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Settings;
using Xunit;
using CatalogApiFactory = Catalog.TestSupport.CatalogApiFactory;
using FakeProductImageStore = Catalog.TestSupport.FakeProductImageStore;
using Mailpit = Notifications.TestSupport.Mailpit;
using NotificationsFixture = Notifications.TestSupport.ServiceFixture;
using NotificationsWorkerFactory = Notifications.TestSupport.NotificationsWorkerFactory;
using PaymentsMappings = Payments.TestSupport.SimulatorMappings;
using ReceiptsApiFactory = Receipts.TestSupport.ReceiptsApiFactory;
using ReceiptsMappings = Receipts.TestSupport.SimulatorMappings;
using ShippingMappings = Shipping.TestSupport.SimulatorMappings;
using ShippingWorkerFactory = Shipping.TestSupport.ShippingWorkerFactory;
using TestAuthHandler = Catalog.TestSupport.TestAuthHandler;

namespace Platform.Composite.Tests;

/// <summary>ADR-226's composite host over one SQL Server, one broker and one Redis pair (§12.1).</summary>
/// <remarks>The hosts are the ones <see cref="CompositeHost.Build"/> returns, on Kestrel and on the defaults
/// file's wiring with its port numbers replaced by free ones. The identity provider is what is stood in for:
/// §12.4's test scheme for a request that states its principal in headers, and for every other each host's own
/// JWT scheme over <see cref="Issuer"/>, whose tokens a hop carries on either route (ADR-231).</remarks>
public sealed partial class CompositeWorld : IAsyncLifetime
{
    /// <summary>How long the composite host may take to have every host ready, one after another.</summary>
    public static readonly TimeSpan ReadyDeadline = TimeSpan.FromMinutes(3);

    /// <summary>The permission ADR-052's read asks of its caller, as the realm names it.</summary>
    public const string DeliveryAddress = "orders:delivery-address";

    // The hosts that fetch a token to call a peer (§11.5), which Issuer signs in the identity provider's place.
    private static readonly string[] Callers = ["web-bff", "shipping-worker", "notifications-worker"];

    // What the realm grants each calling host's service account (§11.5), which Grant narrows for a case.
    private static readonly ConcurrentDictionary<string, string[]> Granted = new()
    {
        ["shipping-worker"] = [DeliveryAddress]
    };

    /// <summary>The issuer every host's JWT scheme trusts in this suite.</summary>
    public static TestIssuer Issuer { get; } = new();

    /// <summary>Replaces what <paramref name="host"/>'s service account is granted, from its next token on.</summary>
    public static void Grant(string host, params string[] permissions) => Granted[host] = permissions;

    private readonly SqlServerContainer _sql = new();

    private readonly RedisContainer _cache = new RedisBuilder(ComposeImage.Of("redis-cache"))
        .WithCommand("--maxmemory-policy", "allkeys-lru")
        .Build();

    private readonly RedisContainer _coordination = new RedisBuilder(ComposeImage.Of("redis-coordination"))
        .WithCommand("--maxmemory-policy", "noeviction")
        .Build();

    private readonly CancellationTokenSource _shutdown = new();

    private readonly Lazy<Task<Seed>> _seed;

    public CompositeWorld() => _seed = new Lazy<Task<Seed>>(SeedAsync);

    private RabbitMqContainer? _broker;
    private CompositeHost? _composite;
    private Task<int>? _run;
    private WireMockServer? _provider;
    private WireMockServer? _carrier;

    private WireMockServer? _fiscalChannel;
    private WireMockServer? _contacts;

    /// <summary>The relay every notice leaves by.</summary>
    public Mailpit Relay { get; } = Mailpit.Plain();

    /// <summary>The configuration the running composite host was built from.</summary>
    public IConfigurationRoot Running { get; private set; } = null!;

    /// <summary>The running composite host, for a host's own container and what ADR-227 read from them.</summary>
    public CompositeHost Composite => _composite!;

    /// <summary>Each line MassTransit has logged in the running composite host, with the host whose logger
    /// factory it reached.</summary>
    public ConcurrentQueue<(string Host, string Line)> BusLog { get; } = [];

    /// <summary>The calls the running composite host's clients have made, by route (ADR-227).</summary>
    public CallCounts Counts { get; private set; } = null!;

    /// <summary>Whether a mapped call is answered in process from here on; the key is read a call (ADR-227).</summary>
    public bool InProcess
    {
        get => _composite!.Grpc.Enabled;
        set => Running[InProcessGrpc.EnabledKey] = value.ToString(CultureInfo.InvariantCulture);
    }

    // Named as the broker permission gate reads it: a fixture that builds §14.1's image from its own context.
    private static string BrokerContextPath() =>
        Path.Combine(PaymentsMappings.RepositoryRoot(), "deploy", "compose", "rabbitmq");

    public async ValueTask InitializeAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        IFutureDockerImage image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(BrokerContextPath())
            .WithDockerfile("Dockerfile")
            // A name of this suite's own: Testcontainers writes the build context to a file named after the image.
            .WithName("ashamray-test-broker-composite:4.1-delayed")
            .WithCleanUp(false)
            .Build();

        // The first account only names the container's default user; every other login is the definitions'.
        _broker = new RabbitMqBuilder(image)
            .WithUsername("ordering-svc")
            .WithPassword(LocalPassword("ordering"))
            .Build();

        await DaemonRetry.CreateAsync(image, ct);
        await Task.WhenAll(
            _sql.StartAsync(ct),
            DaemonRetry.StartAsync(_broker, ct),
            DaemonRetry.StartAsync(_cache, ct),
            DaemonRetry.StartAsync(_coordination, ct),
            Relay.StartAsync(ct));

        _provider = Simulator(PaymentsMappings.Directory());
        _carrier = Simulator(ShippingMappings.Directory());
        _fiscalChannel = Simulator(ReceiptsMappings.Directory());
        _contacts = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });

        // The shipped §7.4 jobs, one a database, as the Compose file runs them before the one service.
        string[] databases = [.. Units.Where(unit => unit.IsSql).Select(unit => unit.Database()).Distinct()];
        int[] exits = await Task.WhenAll(databases.Select(Migrated));

        if (exits.Any(exit => exit != 0))
            throw new InvalidOperationException($"A migrator failed: {string.Join(", ", databases.Zip(exits))}.");

        Running = Configuration();
        _composite = Build(
            Running,
            (host, registrations) =>
            {
                registrations.AddSingleton<ILoggerProvider>(new BusLines(host, BusLog));

                // The line for a message consumed is a debug one, which the host's own providers still drop.
                registrations.Configure<LoggerFilterOptions>(
                    filters => filters.AddFilter<BusLines>(BusLines.Library, LogLevel.Debug));
            });
        Counts = new CallCounts(_composite.Grpc);
        _run = _composite.RunAsync(_shutdown.Token);

        await ReadyAsync(Running, _run);
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();

        if (_run is not null)
            await _run;

        Counts?.Dispose();

        if (_composite is not null)
            await _composite.DisposeAsync();

        _shutdown.Dispose();
        _provider?.Stop();
        _carrier?.Stop();
        _fiscalChannel?.Stop();
        _contacts?.Stop();

        await Relay.DisposeAsync();
        await _coordination.DisposeAsync();
        await _cache.DisposeAsync();

        if (_broker is not null)
            await _broker.DisposeAsync();

        await _sql.DisposeAsync();
    }

    /// <summary>The composite host's configuration over this world, for the named hosts or for every one.</summary>
    /// <remarks>The keys of <see cref="CompositeHost.DefaultsFile"/> with each port it names moved to a free one,
    /// so the addresses that follow from the ports are the file's and not this suite's. A Kestrel endpoint alone
    /// moves to loopback too: the file means every interface, which here a workstation firewall stops to ask
    /// about.</remarks>
    public IConfigurationRoot Configuration(params string[] run)
    {
        IConfigurationRoot defaults = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, CompositeHost.DefaultsFile), optional: false)
            .Build();

        Dictionary<string, int> moved = [];
        Dictionary<string, string?> settings = [];

        // Held until every port is chosen: a listener closed at once hands its port to the next one asked for.
        List<TcpListener> held = [];
        try
        {
            foreach ((string key, string? value) in defaults.AsEnumerable())
            {
                if (value is null)
                    continue;

                string freed = Port().Replace(value, port => Free(moved, held, port.Value));
                settings[key] = KestrelUrl().IsMatch(key) ? OnLoopback(freed) : freed;
            }
        }
        finally
        {
            held.ForEach(listener => listener.Dispose());
        }

        for (int i = 0; i < run.Length; i++)
            settings[$"{CompositeHost.RunSection}:{i.ToString(CultureInfo.InvariantCulture)}"] = run[i];

        foreach ((string host, string key, string value) in HostSettings())
            settings[$"{CompositeHost.HostsSection}:{host}:{key}"] = value;

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>Builds the composite host as its entry point does, with the stand-ins for the identity
    /// provider.</summary>
    /// <remarks>The authority is an argument, which every host reads as the process's own (§11.2): .invalid
    /// never resolves, and no host asks it, because <see cref="Issuer"/> hands each its key.</remarks>
    public static CompositeHost Build(IConfiguration configuration) => Build(configuration, null);

    /// <summary>The same, with a suite's own registrations after the stand-ins: one host's, by its name, and
    /// those of ADR-230's providers for the process.</summary>
    public static CompositeHost Build(
        IConfiguration configuration,
        Action<string, IServiceCollection>? services,
        Action<IServiceCollection>? telemetry = null) =>
        CompositeHost.Build(
            configuration,
            [
                "--environment=Development",
                $"--{AuthenticationExtensions.AuthorityKey}={CatalogApiFactory.UnreachableAuthority}"
            ],
            (host, registrations) =>
            {
                StandIns(host, registrations);
                services?.Invoke(host, registrations);
            },
            telemetry);

    /// <summary>Waits until every named host's own probe passes, or fails when the run ended first.</summary>
    public static async Task ReadyAsync(IConfiguration configuration, Task<int> run)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow + ReadyDeadline;
        while (await CompositeHost.ProbeAsync(configuration) != 0)
        {
            if (run.IsCompleted)
                throw new InvalidOperationException($"The composite host exited {await run} before it was ready.");

            if (DateTimeOffset.UtcNow >= until)
                throw new TimeoutException($"Not every host was ready within {ReadyDeadline}.");

            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A client of the gateway, as a person holding <paramref name="permissions"/> is (§12.4).</summary>
    /// <remarks>With the token that person holds beside the headers: a host that is sent both reads the
    /// headers, and ADR-117's handler forwards the token alone to the host that validates it.</remarks>
    public HttpClient Edge(Guid user, string permissions)
    {
        int port = HealthProbe.PortOf(CompositeHost.EndpointsOf(Running, "gateway"))!.Value;

        HttpClient client = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, permissions);
        client.DefaultRequestHeaders.Add(TestPrincipal.ClientHeader, BuyerClient);
        client.DefaultRequestHeaders.Add(HeaderNames.Authorization, BuyerToken(user));

        return client;
    }

    /// <summary>A client of the BFF's to Notifications with no credential handler, which sends no token.</summary>
    public const string BareDevices = "notifications-devices-bare";

    // The policy scheme that chooses between §12.4's and §11.3's by what a request carries.
    private const string EitherScheme = "TestOrToken";

    /// <summary>The client a buyer's token names in this suite (ADR-120).</summary>
    public const string BuyerClient = "web";

    /// <summary>Runs <paramref name="call"/> inside a request the BFF has authenticated as
    /// <paramref name="buyer"/>, which is where its caller-carrying clients are used (ADR-117).</summary>
    public async Task<T> AsBuyerAsync<T>(Guid buyer, Func<IServiceProvider, Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        WebApplication bff = Composite.Hosts["web-bff"];
        await using AsyncServiceScope scope = bff.Services.CreateAsyncScope();

        DefaultHttpContext request = new() { RequestServices = scope.ServiceProvider };
        request.Request.Headers[TestAuthHandler.UserHeader] = buyer.ToString("D");
        request.Request.Headers[TestPrincipal.ClientHeader] = BuyerClient;
        request.Request.Headers.Authorization = BuyerToken(buyer);
        request.User = TestPrincipal.Read(request.Request.Headers)!;

        IHttpContextAccessor accessor = bff.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = request;
        try
        {
            return await call(scope.ServiceProvider);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    /// <summary>Publishes a product with stock and waits for its price to reach Ordering (ADR-036).</summary>
    public async Task<Guid> PublishedAsync(HttpClient edge, string currency)
    {
        ArgumentNullException.ThrowIfNull(edge);
        CancellationToken ct = TestContext.Current.CancellationToken;

        HttpResponseMessage published = await edge.PostAsJsonAsync(
            "/api/v1/catalog/products",
            new
            {
                commandId = Guid.CreateVersion7(),
                name = "Walnut desk lamp",
                imageKey = (string?)null,
                amount = 19.90m,
                currency
            },
            ct);
        published.EnsureSuccessStatusCode();
        Guid product = await published.Content.ReadFromJsonAsync<Guid>(ct);

        (await edge.PutAsJsonAsync($"/api/v1/inventory/stock/{product}", new { onHand = 10 }, ct))
            .EnsureSuccessStatusCode();

        DateTimeOffset until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        while (!await AnyAsync("Ordering", "SELECT 1 FROM ordering.ProductPrices WHERE ProductId = @p0", product))
        {
            if (DateTimeOffset.UtcNow >= until)
                throw new TimeoutException("The product's price did not reach Ordering.");

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        return product;
    }

    /// <summary>Places an order for one <paramref name="product"/> as the buyer <paramref name="edge"/> is.</summary>
    public static async Task<Guid> PlacedAsync(HttpClient edge, Guid product, string currency)
    {
        ArgumentNullException.ThrowIfNull(edge);
        CancellationToken ct = TestContext.Current.CancellationToken;

        HttpResponseMessage placed = await edge.PostAsJsonAsync(
            "/api/v1/orders",
            new
            {
                commandId = Guid.CreateVersion7(),
                items = new[] { new { productId = product, quantity = 1 } },
                shippingAddress = new
                {
                    line1 = "1 Test Street",
                    line2 = (string?)null,
                    city = "Almaty",
                    postalCode = "050000",
                    country = "KZ"
                },
                currency
            },
            ct);

        if (!placed.IsSuccessStatusCode)
            throw new InvalidOperationException(await placed.Content.ReadAsStringAsync(ct));

        return await placed.Content.ReadFromJsonAsync<Guid>(ct);
    }

    /// <summary>One product on sale and one order placed for it, made once for the suites that read them.</summary>
    public Task<Seed> SeededAsync() => _seed.Value;

    private async Task<Seed> SeedAsync()
    {
        const string currency = "EUR";
        Guid buyer = Guid.CreateVersion7();
        using HttpClient edge = Edge(buyer, "catalog:write inventory:admin orders:write");

        Guid product = await PublishedAsync(edge, currency);

        return new Seed(buyer, product, await PlacedAsync(edge, product, currency), currency);
    }

    /// <summary>A buyer's <c>Authorization</c> header, whose token carries <paramref name="permissions"/>.</summary>
    public static string BuyerToken(Guid buyer, params string[] permissions) =>
        Issuer.Bearer(buyer, BuyerClient, permissions);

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
            .Given(Request.Create().WithPath(NotificationsFixture.UserPath(customer)).UsingGet())
            .RespondWith(
                Response
                    .Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody(user.ToJsonString()));
    }

    /// <summary>Whether a query over one service's database returned any row.</summary>
    public async Task<bool> AnyAsync(string database, string sql, params object[] arguments)
    {
        await using SqlConnection connection = new(Sql(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using SqlCommand command = new($"SELECT CASE WHEN EXISTS ({sql}) THEN 1 ELSE 0 END", connection);
        for (int i = 0; i < arguments.Length; i++)
            command.Parameters.AddWithValue($"@p{i.ToString(CultureInfo.InvariantCulture)}", arguments[i]);

        return (int)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))! == 1;
    }

    // §12.4's test scheme for a request that states its principal in headers and the host's own JWT scheme, told
    // Issuer's key, for any other; and for a host that calls a peer, Issuer's token for its service account.
    private static void StandIns(string host, IServiceCollection services)
    {
        Issuer.Trust(services);

        services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultAuthenticateScheme = EitherScheme;
            o.DefaultChallengeScheme = EitherScheme;
        });

        services
            .AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TestPrincipal>(TestAuthHandler.SchemeName, _ => { })
            .AddPolicyScheme(
                EitherScheme,
                displayName: null,
                either => either.ForwardDefaultSelector = request =>
                    request.Request.Headers.ContainsKey(TestAuthHandler.UserHeader)
                        ? TestAuthHandler.SchemeName
                        : JwtBearerDefaults.AuthenticationScheme);

        if (!Callers.Contains(host))
            return;

        // The address the defaults file gives the BFF's device client, under a name no handler was added to.
        services
            .AddOptions<GrpcClientFactoryOptions>(BareDevices)
            .Configure<IConfiguration>((bare, own) =>
            {
                if (own["GrpcClients:notifications-devices:Address"] is { } address)
                    bare.Address = new Uri(address);
            });

        Guid account = Guid.CreateVersion7();
        services.RemoveAll<ITokenCache>();
        services.AddSingleton<ITokenCache>(
            new IssuedTokens(() => Issuer.Token(account, $"{host}-composite", Granted.GetValueOrDefault(host))));
    }

    private Task<int> Migrated(string database) =>
        UnitConnections.MigratorOf(database) is { } migrator
            ? migrator(Sql(database), null)
            : throw new InvalidOperationException(
                $"No §7.4 job is known for '{database}', which {UnitConnections.ComposeFile} gives a host.");

    // What each unit under deploy/compose/services gives its host, against this world's containers. The
    // connections are every host's, as the Compose file names them; the rest are the few hosts' that ask.
    private IEnumerable<(string Host, string Key, string Value)> HostSettings()
    {
        string cache = _cache.GetConnectionString();
        string coordination = _coordination.GetConnectionString();

        foreach (UnitConnection unit in Units)
        {
            string value = unit.Name switch
            {
                TransportSecurity.BrokerConnection => Account(unit.BrokerService()),
                RedisConnections.Cache => cache,
                RedisConnections.Coordination => coordination,
                _ => Sql(unit.Database())
            };

            yield return (unit.Host, $"ConnectionStrings:{unit.Name}", value);
        }

        foreach (string host in new[] { "catalog-api", "web-bff" })
        {
            // ADR-106's store, which both validate at start; nothing here stores or signs an image.
            yield return (host, "ProductImages:Store:Endpoint", "https://store.invalid");
            yield return (host, "ProductImages:Store:Bucket", "images");
            yield return (host, "ProductImages:Store:Region", "us-east-1");
            yield return (host, "ProductImages:Store:AccessKey", "not-a-real-key");
            yield return (host, "ProductImages:Store:SecretKey", NotASecret);
        }

        yield return ("catalog-api", "ProductImages:Store:PublicBaseUrl", FakeProductImageStore.PublicBase);

        // Both of Payments' hosts name the channel: the worker asks the provider too (ADR-252).
        foreach (string host in (string[])["payments-api", "payments-worker"])
        {
            yield return (host, "Payments:DefaultChannel", "default");
            yield return (host, "Payments:Channels:default:BaseUrl", _provider!.Urls[0] + "/");
            yield return (host, "Payments:Channels:default:ApiKey", LocalPassword("psp"));
        }

        foreach (string host in Callers)
        {
            // §15.4's three, which ValidateOnStart needs to boot; IssuedTokens never presents them.
            yield return (host, "Identity:Client:ClientId", $"{host}-composite");
            yield return (host, "Identity:Client:ClientSecret", NotASecret);
            yield return (host, "Identity:Client:Scope", "commerce-api");
        }

        yield return ("shipping-worker", "Carrier:BaseUrl", _carrier!.Urls[0] + "/");
        yield return ("shipping-worker", "Carrier:ApiKey", ShippingWorkerFactory.LocalCarrierApiKey);
        const string shipping = "shipping-worker";
        yield return (shipping, "Jurisdiction:AddressRetention", ShippingWorkerFactory.InventedAddressRetention);
        yield return (shipping, "Jurisdiction:TrackingRetention", ShippingWorkerFactory.InventedTrackingRetention);
        yield return ("shipping-worker", "Fulfilment:GiveUpAge", ShippingWorkerFactory.InventedGiveUpAge);

        yield return ("receipts-api", "Fiscal:BaseUrl", _fiscalChannel!.Urls[0] + "/");
        yield return ("receipts-api", "Fiscal:ApiKey", ReceiptsApiFactory.LocalFiscalKey);
        yield return ("receipts-api", "Fiscal:SellerName", ReceiptsApiFactory.SellerName);
        yield return ("receipts-api", "Fiscal:SellerTaxId", ReceiptsApiFactory.SellerTaxId);
        yield return (
            "receipts-api",
            "Jurisdiction:ReceiptRetention",
            ReceiptsApiFactory.InventedReceiptRetention);

        string[] responders = ["ordering", "payments", "shipping", "notifications", "bff", "receipts"];
        for (int i = 0; i < responders.Length; i++)
        {
            string index = i.ToString(CultureInfo.InvariantCulture);
            yield return ("privacy-api", $"Privacy:Responders:{index}", responders[i]);
        }

        yield return ("privacy-api", "Privacy:CompletionSlo", "30.00:00:00");

        yield return ("notifications-api", "Jurisdiction:Required:0", "order-placed/email");
        yield return ("gateway", "Ingress:Enabled", "false");

        const string worker = "notifications-worker";
        yield return (worker, "Mail:Host", Relay.Host);
        yield return (worker, "Mail:Port", Relay.Port.ToString(CultureInfo.InvariantCulture));
        yield return (worker, "Mail:From", NotificationsWorkerFactory.LocalFrom);
        yield return (worker, "Mail:Security", "None");
        yield return (worker, "ContactSource:BaseUrl", _contacts!.Urls[0] + "/");
        yield return (worker, "ContactSource:Realm", NotificationsWorkerFactory.LocalRealm);
        yield return (worker, "Jurisdiction:Languages:0", "en");
        yield return (worker, "Jurisdiction:TimeZone", NotificationsWorkerFactory.InventedTimeZone);
        yield return (worker, "Jurisdiction:LogRetention", NotificationsWorkerFactory.InventedLogRetention);
        yield return (worker, "Jurisdiction:ContactRetention", NotificationsWorkerFactory.InventedContactRetention);
        yield return (worker, "Jurisdiction:OrderRetention", NotificationsWorkerFactory.InventedOrderRetention);
        yield return (worker, "Jurisdiction:ConsentRetention", NotificationsWorkerFactory.InventedConsentRetention);
        yield return (worker, "Delivery:GiveUpAge", NotificationsWorkerFactory.InventedGiveUpAge);
    }

    private const string NotASecret = "not-a-real-secret";

    private static readonly IReadOnlyList<UnitConnection> Units =
        UnitConnections.Read(PaymentsMappings.RepositoryRoot());

    private string Sql(string database) =>
        new SqlConnectionStringBuilder(_sql.GetConnectionString()) { InitialCatalog = database }.ConnectionString;

    /// <summary>The broker as one service's account reaches it, under §14.1's local-development password.</summary>
    private string Account(string service) =>
        new UriBuilder(_broker!.GetConnectionString())
        {
            UserName = $"{service}-svc",
            Password = LocalPassword(service)
        }.Uri.ToString();

    private static string LocalPassword(string service) => $"local-dev-{service}";

    private static WireMockServer Simulator(string mappings)
    {
        // Loopback, not every interface, which a workstation firewall stops to ask about.
        WireMockServer server = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
        server.ReadStaticMappings(mappings);

        return server;
    }

    private static string Free(Dictionary<string, int> moved, List<TcpListener> held, string port)
    {
        if (!moved.TryGetValue(port, out int free))
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            held.Add(listener);
            listener.Start();
            free = ((IPEndPoint)listener.LocalEndpoint).Port;
            moved[port] = free;
        }

        return free.ToString(CultureInfo.InvariantCulture);
    }

    private static string OnLoopback(string url)
    {
        BindingAddress address = BindingAddress.Parse(url);

        return $"{address.Scheme}://127.0.0.1:{address.Port.ToString(CultureInfo.InvariantCulture)}{address.PathBase}";
    }

    // The port of an address: after the host's colon, and before a path or the end.
    [GeneratedRegex(@"(?<=:)\d{4,5}(?=/|$)")]
    private static partial Regex Port();

    // The address a host listens on, where every other in the file is one it dials.
    [GeneratedRegex(":Kestrel:Endpoints:[^:]+:Url$", RegexOptions.IgnoreCase)]
    private static partial Regex KestrelUrl();
}

/// <summary>§12.4's test scheme with the client a token names, which a preference write records (ADR-120).</summary>
public sealed class TestPrincipal(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string ClientHeader = "X-Test-Client";

    /// <summary>The claim Notifications reads the client from.</summary>
    public const string ClientClaim = "azp";

    /// <summary>The principal a request's headers state, or null for a request that states none.</summary>
    public static ClaimsPrincipal? Read(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        if (!headers.TryGetValue(TestAuthHandler.UserHeader, out StringValues user))
            return null;

        List<Claim> claims = [new(ClaimTypes.NameIdentifier, user.ToString())];
        if (headers.TryGetValue(ClientHeader, out StringValues client))
            claims.Add(new Claim(ClientClaim, client.ToString()));

        if (headers.TryGetValue(TestAuthHandler.PermissionsHeader, out StringValues granted))
        {
            claims.AddRange(
                granted
                    .ToString()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(permission => new Claim(PermissionClaim.Type, permission)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, TestAuthHandler.SchemeName));
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(
            Read(Request.Headers) is { } principal
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, TestAuthHandler.SchemeName))
                : AuthenticateResult.NoResult());
}

/// <summary>What <see cref="CompositeWorld.SeededAsync"/> made.</summary>
public sealed record Seed(Guid Buyer, Guid Product, Guid Order, string Currency);

/// <summary>One world for the suite, and a category every member class inherits (§12.4).</summary>
[CollectionDefinition(nameof(CompositeCollection), DisableParallelization = true)]
[Trait("Category", "Integration")]
public sealed class CompositeCollection : ICollectionFixture<CompositeWorld>;
