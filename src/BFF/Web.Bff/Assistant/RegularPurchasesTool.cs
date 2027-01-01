// Removed with: Ordering
using System.Text.Json.Nodes;
using Common.Assistant.Tools;
using Grpc.Net.ClientFactory;
using Ordering.Purchases.V1;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>The assistant's read of what its customer buys regularly, under their own token (ADR-365).</summary>
public sealed class RegularPurchasesTool(GrpcClientFactory clients, ILogger<RegularPurchasesTool> log)
    : CustomerToolSource(log)
{
    public const string ListRegularPurchases = "list_regular_purchases";

    public override IReadOnlyList<ToolDescriptor> Tools { get; } =
    [
        new(
            ListRegularPurchases,
            "What I buy regularly",
            $"At most {RegularPurchaseList.MaxProducts} products the signed-in customer buys again and again, what " +
            "is running out first: each one's id, name, unit, how often and how much they buy, and runsOutAt, an " +
            "estimate from their earlier orders. supply is running_out, stocked or lapsed, which they seem to have " +
            "stopped buying. leftOut counts the rest. recorded false means they switched this off.",
            Schema(new JsonObject()),
            Reads,
            ToolSide.Server)
    ];

    public override string Guidance => """
        The tools also read what this customer buys regularly. When the customer asks what they usually buy or are
        running out of, read list_regular_purchases and say that its dates are estimates; never say what their purchases
        suggest about their health, household or habits, and when recorded is false say that they switched it off and
        leave it there. When a tool answers sign_in_expired, ask the customer to send the message again.
        """;

    protected override async Task<ToolOutcome> AnswerAsync(
        string name,
        JsonObject input,
        Guid customer,
        CancellationToken cancellationToken) =>
        name == ListRegularPurchases
            ? await RegularPurchaseList.AnswerAsync(
                clients.CreateClient<RegularPurchases.RegularPurchasesClient>(RegularPurchasesHop.ClientName),
                cancellationToken)
            : Refused("unknown_tool");

    protected override string Unavailable(string name, Exception failure) => "ordering_unavailable";
}
