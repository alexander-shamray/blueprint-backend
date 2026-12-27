using System.Security.Claims;
using System.Security.Cryptography;
using Common.TestSupport;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Notifications.Api.Grpc;
using Notifications.Preferences.V1;
using Shouldly;
using Xunit;
using PreferencesGrpc = Notifications.Preferences.V1.Preferences;

namespace Notifications.Api.Tests;

/// <summary>
/// ADR-120's methods up to the database, which this host cannot reach here: authentication, the client claim, and
/// the refusals the pipeline makes before a transaction opens. The journal itself is the worker suite's.
/// </summary>
public sealed class PreferencesTransportTests : IDisposable
{
    private readonly NotificationsApiFactory _production = new();
    private readonly AuthenticatedApiFactory _authenticated = new();

    public void Dispose()
    {
        _production.Dispose();
        _authenticated.Dispose();
    }

    private static PreferencesGrpc.PreferencesClient Client(NotificationsApiFactory factory, out GrpcChannel channel)
    {
        channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });

        return new PreferencesGrpc.PreferencesClient(channel);
    }

    private static Metadata Caller(string? client = "commerce-app")
    {
        Metadata headers = [new(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString())];
        if (client is not null)
            headers.Add(TestAuthHandler.ClientHeader, client);

        return headers;
    }

    private static SetPreferenceRequest Valid() =>
        new() { Topic = "shipment-dispatched", Channel = "push", OptedIn = false, ReadVersion = "" };

    private async Task<RpcException> RefusedAsync(SetPreferenceRequest request, Metadata caller)
    {
        PreferencesGrpc.PreferencesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            return await Should.ThrowAsync<RpcException>(
                () => client.SetAsync(request, caller, cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);
        }
    }

    [Fact]
    public async Task A_call_with_no_token_is_unauthenticated()
    {
        PreferencesGrpc.PreferencesClient client = Client(_production, out GrpcChannel channel);
        using (channel)
        {
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client
                    .GetAsync(new GetPreferencesRequest(), cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.Unauthenticated);
        }
    }

    [Fact]
    public async Task A_read_by_a_caller_whose_subject_is_not_a_guid_is_every_pair_unset()
    {
        PreferencesGrpc.PreferencesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            // The database is unreachable, so an answer at all means the journal was not asked.
            PreferencesReply reply = await client.GetAsync(
                new GetPreferencesRequest(),
                [new(TestAuthHandler.UserHeader, "service-account-1")],
                cancellationToken: TestContext.Current.CancellationToken);

            reply.Preferences.ShouldNotBeEmpty();
            reply.Preferences.ShouldAllBe(p => p.Source != Preference.Types.Source.Set);
        }
    }

    [Theory]
    [InlineData("topic")]
    [InlineData("channel")]
    [InlineData("version")]
    public async Task A_malformed_write_is_an_invalid_argument_before_any_transaction(string field)
    {
        SetPreferenceRequest request = Valid();
        switch (field)
        {
            case "topic":
                request.Topic = "newsletter";
                break;
            case "channel":
                request.Channel = "fax";
                break;
            default:
                request.ReadVersion = "not-a-guid";
                break;
        }

        // The database is unreachable, so an answer other than InvalidArgument would mean a transaction opened.
        (await RefusedAsync(request, Caller())).StatusCode.ShouldBe(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task A_well_formed_write_from_a_named_client_gets_past_validation_to_the_database()
    {
        // The control for the refusals above: a wrong ClientClaim also yields InvalidArgument, an empty client being
        // refused, so only a write that is not refused shows the service read the claim the token carries.
        RpcException reached = await RefusedAsync(Valid(), Caller());

        reached.StatusCode.ShouldNotBe(StatusCode.InvalidArgument, reached.Status.Detail);
    }

    [Fact]
    public async Task A_failed_call_is_an_http_200_whose_request_metric_carries_the_grpc_status()
    {
        // The label the error-rate queries read (§13.6), off a call this service really fails.
        using RecordedRequests requests = new(_authenticated.Services);

        RpcException failed = await RefusedAsync(Valid(), Caller());
        IReadOnlyDictionary<string, object?> tags = await requests.NextAsync(TestContext.Current.CancellationToken);

        failed.StatusCode.ShouldBe(StatusCode.Unknown);
        tags["http.response.status_code"].ShouldBe(200);
        tags["rpc.grpc.status_code"].ShouldBe((int)StatusCode.Unknown);
    }

    /// <summary>A call the server is still in when its caller gives up.</summary>
    private sealed class HeldCall : Interceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
            TRequest request,
            ServerCallContext context,
            UnaryServerMethod<TRequest, TResponse> continuation)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.CancellationToken);

            return await continuation(request, context);
        }
    }

    [Fact]
    public async Task A_call_its_caller_cancels_is_not_tagged_as_the_servers_failure()
    {
        HeldCall held = new();
        await using WebApplicationFactory<Program> host = _authenticated.WithWebHostBuilder(web =>
            web.ConfigureTestServices(services =>
            {
                services.AddSingleton(held);
                services.AddGrpc(options => options.Interceptors.Add<HeldCall>());
            }));
        using GrpcChannel channel = GrpcChannel.ForAddress(
            host.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = host.Server.CreateHandler() });
        using RecordedRequests requests = new(host.Services);
        using CancellationTokenSource caller = new();

        Task call = new PreferencesGrpc.PreferencesClient(channel)
            .SetAsync(Valid(), Caller(), cancellationToken: caller.Token)
            .ResponseAsync;
        await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await caller.CancelAsync();

        // The status the caller reads depends on which end is first, so the metric is the assertion.
        await Should.ThrowAsync<RpcException>(() => call);
        IReadOnlyDictionary<string, object?> tags = await requests.NextAsync(TestContext.Current.CancellationToken);
        tags["rpc.grpc.status_code"].ShouldBe((int)StatusCode.Cancelled);
    }

    [Fact]
    public async Task A_write_under_a_token_naming_no_client_is_refused_since_the_entry_must_record_one()
    {
        (await RefusedAsync(Valid(), Caller(client: null))).StatusCode.ShouldBe(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task The_client_claim_reaches_the_principal_under_its_own_name()
    {
        // JwtBearer's inbound map, as §11.3 sets it: it renames sub, and a rename of azp would leave every write's
        // client empty and refused. The service reads the claim as "azp".
        SymmetricSecurityKey key = new(RandomNumberGenerator.GetBytes(32));
        JsonWebTokenHandler handler = new() { MapInboundClaims = true };
        string token = handler.CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = "issuer",
                Audience = "audience",
                Claims = new Dictionary<string, object> { ["sub"] = Guid.CreateVersion7().ToString(), ["azp"] = "web" },
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
            });

        TokenValidationResult validated = await handler.ValidateTokenAsync(
            token,
            new TokenValidationParameters
            {
                ValidIssuer = "issuer",
                ValidAudience = "audience",
                IssuerSigningKey = key
            });

        validated.IsValid.ShouldBeTrue();
        validated.ClaimsIdentity.FindFirst(ClaimTypes.NameIdentifier).ShouldNotBeNull("the map ran: a control");
        // The token carries azp, the OIDC claim for the authorized party; the service must read that name.
        validated.ClaimsIdentity.FindFirst(PreferencesService.ClientClaim)!.Value.ShouldBe("web");
    }
}
