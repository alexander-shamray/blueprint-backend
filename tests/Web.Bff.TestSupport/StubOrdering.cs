// Removed with: Ordering
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ordering.Purchases.V1;
using Xunit;

namespace Web.Bff.TestSupport;

/// <summary>A real gRPC server on a loopback port, standing in for Ordering on ADR-365's hop.</summary>
public sealed class StubOrdering : IAsyncLifetime
{
    private readonly ConcurrentQueue<Call> _calls = new();
    private readonly ConcurrentQueue<GetRegularPurchasesReply> _replies = new();
    private readonly ConcurrentQueue<StubPurchase> _purchases = new();

    private WebApplication? _app;

    /// <summary>The address the BFF's gRPC client is pointed at.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Every call this stub has received, in order, recorded before it is answered.</summary>
    public IReadOnlyCollection<Call> Calls => _calls;

    public bool Recorded { get; set; } = true;

    /// <summary>Statuses to fail the next calls with, one per call, before answering normally.</summary>
    public ConcurrentQueue<StatusCode> FailNextWith { get; } = new();

    public async ValueTask InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        // Listen, as ListenLocalhost refuses port 0; Http2 alone, as a cleartext default refuses gRPC's HTTP/2.
        builder.WebHost.ConfigureKestrel(o =>
            o.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));

        builder.Services.AddGrpc();
        builder.Services.AddSingleton(this);

        _app = builder.Build();
        _app.MapGrpcService<StubRegularPurchaseService>();

        await _app.StartAsync();

        Address = new Uri(_app.Urls.Single());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    /// <summary>One more product of the profile, answered after those before it.</summary>
    public void Holds(StubPurchase purchase) => _purchases.Enqueue(purchase);

    /// <summary>The newest reply sent.</summary>
    /// <remarks>Here so a suite beside Web.Bff never names the message, which both define (ADR-019).</remarks>
    public void VerifyLast(RegularPurchasesInteraction interaction, IReadOnlyDictionary<string, Guid> published) =>
        RegularPurchasesContract.Verify(interaction, published, _replies.Last());

    /// <summary>Realises an interaction's <c>Given</c> state and answers each alias's published id.</summary>
    public IReadOnlyDictionary<string, Guid> Publish(RegularPurchasesInteraction interaction)
    {
        Dictionary<string, Guid> published = interaction.Given.ToDictionary(g => g.Alias, _ => Guid.CreateVersion7());
        Recorded = !interaction.SwitchedOff;

        foreach ((string alias, string supply) in interaction.Then)
        {
            ContractPurchase given = interaction.Given.Single(g => g.Alias == alias);
            Holds(new StubPurchase(
                published[alias].ToString(),
                given.Name,
                supply,
                given.Quantity.ToString(CultureInfo.InvariantCulture),
                DateTimeOffset.UtcNow.AddDays(-given.BoughtDaysAgo),
                DateTimeOffset.UtcNow.AddDays(given.RunsOutInDays)));
        }

        return published;
    }

    /// <summary>One call as it arrived, its headers included, since only the receiving end can see them.</summary>
    public sealed record Call(string? Authorization, string? CorrelationId);

    private sealed class StubRegularPurchaseService(StubOrdering stub) : RegularPurchases.RegularPurchasesBase
    {
        public override Task<GetRegularPurchasesReply> Get(
            GetRegularPurchasesRequest request,
            ServerCallContext context)
        {
            stub._calls.Enqueue(
                new Call(
                    context.RequestHeaders.GetValue("authorization"),
                    context.RequestHeaders.GetValue("x-correlation-id")));

            if (stub.FailNextWith.TryDequeue(out StatusCode failure))
                throw new RpcException(new Status(failure, "stubbed failure"));

            GetRegularPurchasesReply reply = new() { Recorded = stub.Recorded };

            foreach (StubPurchase held in stub._purchases)
            {
                RegularPurchase purchase = new()
                {
                    ProductId = held.ProductId,
                    Unit = "C62",
                    PurchaseDays = 3,
                    IntervalDays = "9.5",
                    LastBoughtAt = held.BoughtAt.ToTimestamp(),
                    LastQuantity = held.Quantity,
                    RunsOutAt = held.RunsOutAt.ToTimestamp(),
                    Supply = held.Supply
                };

                if (held.Name is not null)
                    purchase.ProductName = held.Name;

                reply.Purchase.Add(purchase);
            }

            stub._replies.Enqueue(reply);

            return Task.FromResult(reply);
        }
    }
}

/// <summary>A product as the stub answers it, its text fields free to break the contract.</summary>
public sealed record StubPurchase(
    string ProductId,
    string? Name,
    string Supply,
    string Quantity,
    DateTimeOffset BoughtAt,
    DateTimeOffset RunsOutAt);
