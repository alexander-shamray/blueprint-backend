using System.Net;

namespace Ordering.Infrastructure.Pricing;

/// <summary>The two calls that end a reservation, which no request waits on (ADR-351).</summary>
internal interface IReservationSettler
{
    /// <summary>Returns once the service has taken the call, and throws for anything else.</summary>
    Task SettleAsync(Guid order, ReservationCall call, CancellationToken ct);
}

/// <remarks>A client apart from <see cref="HttpPricingStep"/>'s, whose circuit the calls a service refuses here would
/// otherwise open on the customers waiting for a price.</remarks>
internal sealed class HttpReservationSettler(HttpClient http) : IReservationSettler
{
    public async Task SettleAsync(Guid order, ReservationCall call, CancellationToken ct)
    {
        string path = $"{HttpPricingStep.ReservationPath(order)}/" +
            (call is ReservationCall.Commit ? "commit" : "release");
        using HttpResponseMessage response = await http.PostAsync(path, content: null, ct);

        // The one answer the document gives, since a 200 may be a proxy's page.
        if (response.StatusCode is not HttpStatusCode.NoContent)
            throw new HttpRequestException($"The pricing service answered {(int)response.StatusCode}.");
    }
}
