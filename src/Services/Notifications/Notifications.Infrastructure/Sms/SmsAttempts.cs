using System.Net;
using Notifications.Application.Sms;

namespace Notifications.Infrastructure.Sms;

/// <summary>Reads each answer whole inside the attempt, and counts an attempt the pipeline may repeat.</summary>
/// <remarks>So a stalled or oversize body is an attempt the pipeline bounds and retries (§9.7).</remarks>
internal sealed class SmsAttempts(SmsMetrics metrics, string provider) : DelegatingHandler
{
    /// <remarks><c>cancellationToken</c>, not <c>ct</c>: CA1725 keeps the base name (ADR-019).</remarks>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;

        try
        {
            response = await base.SendAsync(request, cancellationToken);
            await response.Content.LoadIntoBufferAsync(SmsHop.MaxAnswerBytes, cancellationToken);

            if (IsTransient(response.StatusCode))
                metrics.Unavailable(SmsFault.Transient, provider);

            return response;
        }
        catch (Exception ex)
        {
            response?.Dispose();

            // Not a cancellation, which may be the caller's; timeouts are counted in the pipeline's OnTimeout.
            if (ex is HttpRequestException)
                metrics.Unavailable(SmsFault.Transient, provider);

            throw;
        }
    }

    internal static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
}
