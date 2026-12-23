namespace Exchange.Application.Connector;

/// <summary>§3.1's port to the neutral ERP exchange protocol (ADR-367).</summary>
/// <remarks>A null page is a cursor the connector no longer holds; any other failure throws (ADR-367).</remarks>
public interface IErpConnector
{
    Task<ErpCapabilities> GetCapabilitiesAsync(CancellationToken ct);

    Task<ErpPage<ErpProduct>?> ReadProductsAsync(string? after, CancellationToken ct);

    Task<ErpPage<ErpPrice>?> ReadPricesAsync(string? after, CancellationToken ct);

    /// <param name="code">What the ERP knows the location by.</param>
    /// <param name="snapshot">Whether to read every batch, rather than those changed since the cursor.</param>
    Task<ErpStockPage?> ReadStockAsync(string code, string? after, bool snapshot, CancellationToken ct);
}
