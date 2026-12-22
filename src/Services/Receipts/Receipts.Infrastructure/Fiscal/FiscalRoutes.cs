using Receipts.Domain.Documents;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Where a payment channel's receipts go, and the means it is stated as (ADR-363).</summary>
/// <param name="channels">Every configured fiscal channel, <see cref="Default"/> among them.</param>
/// <param name="byPaymentChannel">A fiscal channel by payment channel; one it lacks goes to the default.</param>
/// <param name="means">A means code by payment channel.</param>
internal sealed class FiscalRoutes(
    IReadOnlySet<string> channels,
    IReadOnlyDictionary<string, string> byPaymentChannel,
    IReadOnlyDictionary<string, string> means)
{
    /// <summary>The channel <c>Fiscal:BaseUrl</c> addresses, and the migration gave what was there to.</summary>
    public const string Default = "default";

    public bool Holds(string channel) => channels.Contains(channel);

    /// <summary>The one channel for these payments, or null where they go to different ones.</summary>
    public string? For(IReadOnlyList<ReceiptPayment> payments)
    {
        string[] chosen = [.. payments.Select(p => ChannelFor(p.Channel)).Distinct(StringComparer.Ordinal)];

        return chosen.Length > 1 ? null : chosen.FirstOrDefault() ?? Default;
    }

    /// <summary>Null where nothing says, since a guess would stand on a legal record.</summary>
    public string? MeansOf(string? paymentChannel) =>
        paymentChannel is null ? null : means.GetValueOrDefault(paymentChannel);

    private string ChannelFor(string? paymentChannel) =>
        paymentChannel is null ? Default : byPaymentChannel.GetValueOrDefault(paymentChannel, Default);
}
