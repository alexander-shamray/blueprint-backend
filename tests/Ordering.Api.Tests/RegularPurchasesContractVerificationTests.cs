using Grpc.Core;
using Grpc.Net.Client;
using Ordering.Purchases.V1;
using Ordering.TestSupport;
using Shouldly;
using Web.Bff.TestSupport;
using Xunit;
using PurchasesClient = Ordering.Purchases.V1.RegularPurchases.RegularPurchasesClient;

namespace Ordering.Api.Tests;

/// <summary>The provider's half of the consumer-driven contract in <see cref="RegularPurchasesContract"/>, and who
/// may ask (ADR-365).</summary>
/// <remarks>Linked in rather than referenced (ADR-023).</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class RegularPurchasesContractVerificationTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Caller = Guid.CreateVersion7();

    private GrpcChannel _channel = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PurchasesClient Purchases => new(_channel);

    public static TheoryData<string> Answered => [.. RegularPurchasesContract.Descriptions];

    public async ValueTask InitializeAsync()
    {
        _channel = GrpcChannel.ForAddress(
            fixture.Factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = fixture.Factory.Server.CreateHandler() });

        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();

        return ValueTask.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(Answered))]
    public async Task Ordering_answers_what_the_contract_promises(string description)
    {
        RegularPurchasesInteraction interaction = RegularPurchasesContract.Named(description);
        IReadOnlyDictionary<string, Guid> published = await PublishAsync(interaction);

        GetRegularPurchasesReply reply = await AskAsync(Caller);

        RegularPurchasesContract.Verify(interaction, published, reply);
    }

    [Fact]
    public async Task Another_customer_is_answered_their_own_profile_and_never_this_one()
    {
        await PublishAsync(RegularPurchasesContract.Interactions[0]);

        (await AskAsync(Guid.CreateVersion7())).Purchase.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_caller_with_no_token_and_one_without_the_permission_are_refused()
    {
        (await StatusOfAsync([])).ShouldBe(StatusCode.Unauthenticated);

        // The BFF's own service account, whose credential must not buy a customer's profile (ADR-365).
        (await StatusOfAsync([new Metadata.Entry(TestAuthHandler.UserHeader, "service-account-web-bff")]))
            .ShouldBe(StatusCode.PermissionDenied);
    }

    private async Task<StatusCode> StatusOfAsync(Metadata headers) =>
        (await Should.ThrowAsync<RpcException>(() =>
            Purchases.GetAsync(new GetRegularPurchasesRequest(), headers, cancellationToken: Ct).ResponseAsync))
        .StatusCode;

    private async Task<GetRegularPurchasesReply> AskAsync(Guid customer) =>
        await Purchases.GetAsync(
            new GetRegularPurchasesRequest(),
            [
                new Metadata.Entry(TestAuthHandler.UserHeader, customer.ToString()),
                new Metadata.Entry(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write)
            ],
            cancellationToken: Ct);

    private async Task<IReadOnlyDictionary<string, Guid>> PublishAsync(RegularPurchasesInteraction interaction)
    {
        Dictionary<string, Guid> published = [];

        if (interaction.SwitchedOff)
        {
            await fixture.ExecuteAsync(
                """
                INSERT INTO ordering.RegularPurchaseOptOuts (CustomerId, SwitchedOffAt, ErasedUnder)
                VALUES ({0}, SYSDATETIMEOFFSET(), '[]');
                """,
                Caller);
        }

        foreach (ContractPurchase given in interaction.Given)
        {
            Guid product = Guid.CreateVersion7();
            DateTimeOffset bought = DateTimeOffset.UtcNow.AddDays(-given.BoughtDaysAgo);
            published.Add(given.Alias, product);
            await fixture.ExecuteAsync(
                """
                INSERT INTO ordering.RegularPurchases
                    (CustomerId, ProductId, PurchaseDays, FirstBoughtAt, LastBoughtAt, LastQuantity, RunsOutAt)
                VALUES ({0}, {1}, 3, {2}, {3}, {4}, {5});
                """,
                Caller,
                product,
                bought.AddDays(-20),
                bought,
                given.Quantity,
                DateTimeOffset.UtcNow.AddDays(given.RunsOutInDays));

            if (given.Name is not null)
            {
                await fixture.ExecuteAsync(
                    "INSERT INTO ordering.Products (ProductId, Name, NamedAt) VALUES ({0}, {1}, SYSDATETIMEOFFSET())",
                    product,
                    given.Name);
            }
        }

        return published;
    }
}
