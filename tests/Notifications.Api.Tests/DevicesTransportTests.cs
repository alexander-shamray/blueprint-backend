using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Notifications.Application.Devices;
using Notifications.Devices.V1;
using Shouldly;
using Xunit;
using DevicesGrpc = Notifications.Devices.V1.Devices;

namespace Notifications.Api.Tests;

/// <summary>
/// ADR-117's methods up to the database, which this host cannot reach here: authentication, and the refusals the
/// pipeline makes before a transaction opens. The rows themselves are the worker suite's, over a real database.
/// </summary>
public sealed class DevicesTransportTests : IDisposable
{
    private const string Marker = "fcm-value-that-must-never-appear-in-a-status";

    // One byte short, and none of them zero, so a detail quoting the key in either form would be seen.
    private static readonly byte[] ShortKey = [.. Enumerable.Range(1, DeviceLimits.KeyLength - 1).Select(i => (byte)i)];

    private readonly NotificationsApiFactory _production = new();
    private readonly AuthenticatedApiFactory _authenticated = new();

    public void Dispose()
    {
        _production.Dispose();
        _authenticated.Dispose();
    }

    private static DevicesGrpc.DevicesClient Client(NotificationsApiFactory factory, out GrpcChannel channel)
    {
        channel = GrpcChannel.ForAddress(
            factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });

        return new DevicesGrpc.DevicesClient(channel);
    }

    private static Metadata Caller() => [new(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString())];

    private static RegisterRequest Valid() =>
        new()
        {
            InstallationId = Guid.CreateVersion7().ToString(),
            Platform = "fcm",
            AppId = "com.example.shop",
            Token = Marker,
            Sequence = 1,
            Key = ByteString.CopyFrom(new byte[DeviceLimits.KeyLength])
        };

    [Fact]
    public async Task A_call_with_no_token_is_unauthenticated()
    {
        // The production scheme: the subject is the caller's token's, so no token means no subject to register.
        DevicesGrpc.DevicesClient client = Client(_production, out GrpcChannel channel);
        using (channel)
        {
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.RegisterAsync(Valid(), cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.Unauthenticated);
        }
    }

    [Fact]
    public async Task An_installation_id_that_is_not_a_guid_is_an_invalid_argument()
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            RegisterRequest request = Valid();
            request.InstallationId = "not-a-guid";

            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.RegisterAsync(request, Caller(), cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
        }
    }

    [Theory]
    [InlineData("platform")]
    [InlineData("token")]
    [InlineData("dot-segment")]
    [InlineData("sequence")]
    [InlineData("key")]
    public async Task A_malformed_registration_is_an_invalid_argument_that_quotes_no_value(string field)
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            RegisterRequest request = Valid();
            switch (field)
            {
                case "platform":
                    request.Platform = "sms";
                    break;
                case "token":
                    request.Token = Marker + " with a space";
                    break;
                case "dot-segment":
                    request.Token = "..";
                    break;
                case "key":
                    request.Key = ByteString.CopyFrom(ShortKey);
                    break;
                default:
                    request.Sequence = 0;
                    break;
            }

            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.RegisterAsync(request, Caller(), cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            // Before the transaction, so the unreachable database is never asked; and no value in the detail (§13.4).
            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
            refused.Status.Detail.ShouldNotContain(Marker);
            refused.Status.Detail.ShouldNotContain(Convert.ToHexString(ShortKey), Case.Insensitive);
            refused.Status.Detail.ShouldNotContain(Convert.ToBase64String(ShortKey));
        }
    }

    [Fact]
    public async Task A_sign_out_with_no_sequence_is_an_invalid_argument()
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.SignOutAsync(
                        new SignOutRequest { InstallationId = Guid.CreateVersion7().ToString(), Sequence = 0 },
                        Caller(),
                        cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
        }
    }

    [Fact]
    public async Task A_sign_out_by_a_caller_whose_subject_is_not_a_guid_is_refused_only_for_its_sequence()
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            // The sequence is malformed so that the validator answers: past it is the database, unreachable here.
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.SignOutAsync(
                        new SignOutRequest { InstallationId = Guid.CreateVersion7().ToString(), Sequence = 0 },
                        [new(TestAuthHandler.UserHeader, "service-account-1")],
                        cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
            refused.Status.Detail.ShouldContain("Sequence");
            refused.Status.Detail.ShouldNotContain("SubjectId");
        }
    }

    [Fact]
    public async Task A_sign_out_of_every_device_takes_the_subject_of_the_callers_token()
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.SignOutAllAsync(
                        new SignOutAllRequest(),
                        [new(TestAuthHandler.UserHeader, Guid.Empty.ToString())],
                        cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
            refused.Status.Detail.ShouldContain("SubjectId");
        }
    }

    [Fact]
    public async Task A_sign_out_by_an_empty_subject_is_an_invalid_argument()
    {
        DevicesGrpc.DevicesClient client = Client(_authenticated, out GrpcChannel channel);
        using (channel)
        {
            RpcException refused = await Should.ThrowAsync<RpcException>(
                () => client.SignOutAsync(
                        new SignOutRequest { InstallationId = Guid.CreateVersion7().ToString(), Sequence = 1 },
                        [new(TestAuthHandler.UserHeader, Guid.Empty.ToString())],
                        cancellationToken: TestContext.Current.CancellationToken)
                    .ResponseAsync);

            refused.StatusCode.ShouldBe(StatusCode.InvalidArgument);
            refused.Status.Detail.ShouldContain("SubjectId");
        }
    }
}
