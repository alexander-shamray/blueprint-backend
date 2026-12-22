using Microsoft.Extensions.Options;
using Receipts.Application.Fiscal;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Resolves a fiscal channel's adapter over its own named client (ADR-363).</summary>
internal sealed class FiscalChannels(IHttpClientFactory clients, FiscalRoutes routes, IOptions<FiscalOptions> options)
{
    /// <exception cref="FiscalChannelUnavailableException">A receipt was given to one that is no longer configured.
    /// </exception>
    public IFiscalChannel For(string name) =>
        routes.Holds(name)
            ? new HttpFiscalChannel(clients.CreateClient(FiscalHop.ClientFor(name)), options.Value, routes)
            : throw new FiscalChannelUnavailableException($"No fiscal channel named '{name}' is configured.");
}
