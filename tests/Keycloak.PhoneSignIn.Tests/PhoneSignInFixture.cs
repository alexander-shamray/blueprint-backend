using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Common.TestSupport;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using Testcontainers.Keycloak;
using Xunit;

namespace Keycloak.PhoneSignIn.Tests;

/// <summary>
/// The image deploy/keycloak/phone-sign-in builds, importing the realm Compose imports, configured as Compose
/// configures it and sending through the SMS simulator Compose runs, from its own mappings (ADR-303).
/// </summary>
public sealed partial class PhoneSignInFixture : IAsyncLifetime
{
    public const string Realm = "commerce";

    /// <summary>The browser client the compose README's login names, and one of its redirect addresses.</summary>
    public const string Client = "web-app";
    public const string RedirectUri = "http://localhost:5173/signed-in";

    /// <summary>RFC 7636's own example pair, as the client is public and PKCE-only (§11.5).</summary>
    public const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string Challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

    /// <summary>The bootstrap admin, literals the builder also sets, as the module exposes no accessor.</summary>
    private const string AdminUser = "admin";
    private const string AdminPassword = "admin";

    /// <summary>The simulator's name on the network, the host Compose's base address names.</summary>
    private const string SimulatorAlias = "sms-simulator";
    private const int SimulatorPort = 80;

    private INetwork? _network;
    private IFutureDockerImage? _image;
    private IContainer? _simulator;
    private KeycloakContainer? _keycloak;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public Uri Base => new(_keycloak!.GetBaseAddress().TrimEnd('/') + "/");

    private Uri Simulator => new($"http://{_simulator!.Hostname}:{_simulator.GetMappedPublicPort(SimulatorPort)}/");

    public async ValueTask InitializeAsync()
    {
        TestcontainersWarmUp.Ensure();
        string root = RepositoryRoot();

        _network = new NetworkBuilder().Build();

        // A name of this suite's own, as Testcontainers writes the build context to a file named after the image,
        // and the tag of the Keycloak it is built on, which the module reads to choose the port it waits on.
        string image = $"ashamray-test-keycloak-phone-sign-in:{ComposeImage.Keycloak().Split(':')[^1]}";

        // CI's integration stage builds this checkout's image from the layer cache and names it here.
        _image = Environment.GetEnvironmentVariable("PHONE_SIGN_IN_IMAGE") == image
            ? null
            : new ImageFromDockerfileBuilder()
                .WithDockerfileDirectory(Path.Combine(root, "deploy", "keycloak", "phone-sign-in"))
                .WithDockerfile("Dockerfile")
                .WithName(image)
                .WithCleanUp(false)
                .Build();

        _simulator = new ContainerBuilder(ComposeImage.Of(SimulatorAlias))
            .WithNetwork(_network)
            .WithNetworkAliases(SimulatorAlias)
            .WithCommand("--ReadStaticMappings", "true")
            .WithBindMount(
                Path.Combine(root, "deploy", "compose", "sms-simulator", "mappings"),
                "/app/__admin/mappings",
                AccessMode.ReadOnly)
            .WithPortBinding(SimulatorPort, true)
            .WithWaitStrategy(
                Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(r => r.ForPort(SimulatorPort).ForPath("/__admin/mappings")))
            .Build();

        KeycloakBuilder keycloak = (_image is null ? new KeycloakBuilder(image) : new KeycloakBuilder(_image))
            .WithUsername(AdminUser)
            .WithPassword(AdminPassword)
            .WithNetwork(_network)
            .WithResourceMapping(
                FilePath.Of(Path.Combine(root, "deploy", "compose", "keycloak", "realm-export.json")),
                DirectoryPath.Of("/opt/keycloak/data/import/"))
            .WithCommand("--import-realm");

        foreach ((string name, string value) in ComposeOptions(root))
            keycloak = keycloak.WithEnvironment(name, value);

        _keycloak = keycloak.Build();

        await _network.CreateAsync(TestContext.Current.CancellationToken);
        if (_image is not null)
            await DaemonRetry.CreateAsync(_image, TestContext.Current.CancellationToken);
        await DaemonRetry.StartAsync(_simulator, TestContext.Current.CancellationToken);
        await DaemonRetry.StartAsync(_keycloak, TestContext.Current.CancellationToken);
        await WaitForRealmAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        if (_keycloak is not null)
            await _keycloak.DisposeAsync();
        if (_simulator is not null)
            await _simulator.DisposeAsync();
        if (_network is not null)
            await _network.DisposeAsync();
    }

    public Browser NewBrowser() => new(_http);

    /// <summary>The authorization request a client's button starts, asking for the telephone or not.</summary>
    public Uri Authorize(bool phone)
    {
        string query = string.Join(
            "&",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client_id"] = Client,
                ["response_type"] = "code",
                ["scope"] = "openid",
                ["redirect_uri"] = RedirectUri,
                ["code_challenge"] = Challenge,
                ["code_challenge_method"] = "S256"
            }
            .Concat(phone ? [new KeyValuePair<string, string>("sign_in", "phone")] : [])
            .Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));

        return new Uri(Base, $"realms/{Realm}/protocol/openid-connect/auth?{query}");
    }

    /// <summary>From here on the simulator answers 422 for this number alone, ahead of its own mappings.</summary>
    public async Task RefuseSendsToAsync(string number)
    {
        using HttpResponseMessage response = await _http.PostAsJsonAsync(
            new Uri(Simulator, "__admin/mappings"),
            new
            {
                Priority = 1,
                Request = new
                {
                    Methods = (string[])["PUT"],
                    Body = new
                    {
                        // Anchored as refused.json is, the plus sign escaped or not.
                        Matcher = new
                        {
                            Name = "RegexMatcher",
                            Pattern = $"\"to\"\\s*:\\s*\"(?:.u002B|[+]){number.TrimStart('+')}\""
                        }
                    }
                },
                Response = new { StatusCode = 422 }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The codes the simulator was sent for a number, newest first, read from its request journal.</summary>
    public async Task<IReadOnlyList<string>> CodesSentToAsync(string number)
    {
        JsonElement requests = await _http.GetFromJsonAsync<JsonElement>(
            new Uri(Simulator, "__admin/requests"),
            TestContext.Current.CancellationToken);

        return
        [
            .. requests
                .EnumerateArray()
                .Select(entry => entry.GetProperty("Request"))
                .Where(request => request.TryGetProperty("Body", out JsonElement body)
                                  && body.ValueKind == JsonValueKind.String)
                .Select(request => (
                    At: request.GetProperty("DateTime").GetDateTime(),
                    Message: JsonDocument.Parse(request.GetProperty("Body").GetString()!).RootElement))
                .Where(sent => sent.Message.GetProperty("to").GetString() == number)
                .OrderByDescending(sent => sent.At)
                .Select(sent => Digits().Match(sent.Message.GetProperty("text").GetString()!).Value)
        ];
    }

    /// <summary>The token a code from the redirect buys, as the client's own exchange would.</summary>
    public async Task<JsonElement> ExchangeAsync(Uri redirect)
    {
        string code = redirect.Query
            .TrimStart('?')
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .Single(pair => pair[0] == "code")[1];

        using FormUrlEncodedContent form = new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = Client,
            ["code"] = Uri.UnescapeDataString(code),
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = Verifier
        });

        using HttpResponseMessage response = await _http.PostAsync(
            new Uri(Base, $"realms/{Realm}/protocol/openid-connect/token"),
            form,
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        string payload = body.GetProperty("access_token").GetString()!.Split('.')[1];

        return JsonDocument.Parse(Base64Url(payload)).RootElement;
    }

    /// <summary>The users holding the number, as the admin API answers an exact attribute search.</summary>
    public async Task<JsonElement[]> UsersHoldingAsync(string number)
    {
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(Base, $"admin/realms/{Realm}/users?q=phoneNumber:{Uri.EscapeDataString(number)}&exact=true"));
        using HttpResponseMessage response = await AsAdminAsync(request);
        response.EnsureSuccessStatusCode();

        JsonElement users =
            await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        return [.. users.EnumerateArray()];
    }

    /// <summary>A user an administrator wrote the number on, verified or not, its proof lapsing then; its id.</summary>
    public async Task<string> CreateUserAsync(string number, bool verified, DateTimeOffset? provedUntil = null)
    {
        DateTimeOffset until = provedUntil ?? DateTimeOffset.UtcNow.AddDays(1);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(Base, $"admin/realms/{Realm}/users"))
        {
            Content = JsonContent.Create(new
            {
                username = $"customer-{Guid.CreateVersion7():N}",
                enabled = true,
                firstName = "Айгерім",
                lastName = "Сейітқызы",
                email = $"{Guid.CreateVersion7():N}@example.test",
                emailVerified = true,
                attributes = new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["phoneNumber"] = [number],
                    ["phoneNumberVerified"] = [verified ? "true" : "false"],
                    ["phoneNumberVerifiedUntil"] =
                        [until.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)]
                }
            })
        };

        using HttpResponseMessage response = await AsAdminAsync(request);
        response.EnsureSuccessStatusCode();

        return response.Headers.Location!.Segments[^1];
    }

    /// <summary>Gives a user one of the platform's own roles, as the shop's administrator does for its staff.</summary>
    public async Task GrantRoleAsync(string user, string client, string role)
    {
        JsonElement clients = await ReadAsAdminAsync($"clients?clientId={client}");
        string id = clients.EnumerateArray().Single().GetProperty("id").GetString()!;
        JsonElement granted = await ReadAsAdminAsync($"clients/{id}/roles/{Uri.EscapeDataString(role)}");

        using HttpRequestMessage request = new(
            HttpMethod.Post,
            new Uri(Base, $"admin/realms/{Realm}/users/{user}/role-mappings/clients/{id}"))
        {
            Content = JsonContent.Create(new[] { granted })
        };
        using HttpResponseMessage response = await AsAdminAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private async Task<JsonElement> ReadAsAdminAsync(string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(Base, $"admin/realms/{Realm}/{path}"));
        using HttpResponseMessage response = await AsAdminAsync(request);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    /// <summary>A verified holder with an authenticator application, which only a partial import gives.</summary>
    public async Task CreateUserWithSecondFactorAsync(string number)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(Base, $"admin/realms/{Realm}/partialImport"))
        {
            Content = JsonContent.Create(new
            {
                ifResourceExists = "FAIL",
                users = new[]
                {
                    new
                    {
                        username = $"customer-{Guid.CreateVersion7():N}",
                        enabled = true,
                        firstName = "Айгерім",
                        lastName = "Сейітқызы",
                        email = $"{Guid.CreateVersion7():N}@example.test",
                        emailVerified = true,
                        attributes = new Dictionary<string, string[]>(StringComparer.Ordinal)
                        {
                            ["phoneNumber"] = [number],
                            ["phoneNumberVerified"] = ["true"]
                        },
                        credentials = new[]
                        {
                            new
                            {
                                type = "otp",
                                userLabel = "test",
                                secretData = JsonSerializer.Serialize(
                                    new { value = Guid.CreateVersion7().ToString("N") }),
                                credentialData = JsonSerializer.Serialize(new
                                {
                                    subType = "totp",
                                    digits = 6,
                                    counter = 0,
                                    period = 30,
                                    algorithm = "HmacSHA1"
                                })
                            }
                        }
                    }
                }
            })
        };

        using HttpResponseMessage response = await AsAdminAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpResponseMessage> AsAdminAsync(HttpRequestMessage request)
    {
        using FormUrlEncodedContent form = new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "password",
            ["client_id"] = "admin-cli",
            ["username"] = AdminUser,
            ["password"] = AdminPassword
        });

        using HttpResponseMessage token = await _http.PostAsync(
            new Uri(Base, "realms/master/protocol/openid-connect/token"),
            form,
            TestContext.Current.CancellationToken);
        token.EnsureSuccessStatusCode();

        JsonElement body = await token.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", body.GetProperty("access_token").GetString());

        return await _http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Polls until the imported realm answers, a later event than the process listening (§14.1).</summary>
    private async Task WaitForRealmAsync()
    {
        Uri discovery = new(Base, $"realms/{Realm}/.well-known/openid-configuration");
        for (int attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                using HttpResponseMessage response =
                    await _http.GetAsync(discovery, TestContext.Current.CancellationToken);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }

        throw new InvalidOperationException($"Keycloak never served realm '{Realm}'; the import may have failed.");
    }

    /// <summary>The authenticator's options as Compose's keycloak block sets them, so the stack's run.</summary>
    internal static (string Name, string Value)[] ComposeOptions(string root)
    {
        (string Name, string Value)[] options =
        [
            .. File.ReadAllLines(Path.Combine(root, "deploy", "compose", "infrastructure.yml"))
                .Select(line => Option().Match(line))
                .Where(match => match.Success)
                .Select(match => (match.Groups["name"].Value, match.Groups["value"].Value))
        ];

        return options.Length == 3
            ? options
            : throw new InvalidOperationException(
                $"Compose's keycloak block sets {options.Length} phone sign-in options where three were expected.");
    }

    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }

    private static byte[] Base64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');

        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }

    [GeneratedRegex(@"^\s+(?<name>KC_SPI_AUTHENTICATOR__PHONE_SIGN_IN__[A-Z_]+):\s*""(?<value>[^""]*)""\s*$")]
    private static partial Regex Option();

    [GeneratedRegex(@"\d{6}")]
    private static partial Regex Digits();
}

/// <summary>§12.4's per-assembly collection: one Keycloak, and a category every member class inherits.</summary>
[CollectionDefinition(nameof(PhoneSignInCollection))]
[Trait("Category", "Integration")]
public sealed class PhoneSignInCollection : ICollectionFixture<PhoneSignInFixture>;
