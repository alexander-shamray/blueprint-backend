using Microsoft.Extensions.DependencyInjection;

namespace Common.Web;

/// <summary>Whether a named client's calls carry this host's caller and not this host's own credential.</summary>
/// <remarks>Read by ADR-227's composite host alone, which answers such a call in process as the principal this
/// host authenticated; a host on its own reads it nowhere.</remarks>
public sealed class CallerCarriage
{
    public bool CarriesCaller { get; set; }
}

public static class CallerCarriageExtensions
{
    /// <summary>Declares the client one that forwards its caller's token, beside the handler that does.</summary>
    public static IHttpClientBuilder CarriesCaller(this IHttpClientBuilder client)
    {
        ArgumentNullException.ThrowIfNull(client);

        client.Services.Configure<CallerCarriage>(client.Name, carriage => carriage.CarriesCaller = true);

        return client;
    }
}
