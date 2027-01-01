// Removed with: Ordering
using Common.Infrastructure.Identity;
using Microsoft.Net.Http.Headers;

namespace Web.Bff.Assistant;

/// <summary>Puts the customer's own token on a call their assistant's turn or scan makes (ADR-365, §11.5).</summary>
/// <remarks><see cref="CallerTokenHandler"/> reads the request, which a turn outlives.</remarks>
[OutboundCredential]
internal sealed class TurnCredentialHandler(TurnCredential turn) : DelegatingHandler
{
    // cancellationToken rather than ct: CA1725 keeps the base parameter name (ADR-019).
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // Thrown rather than sent bare, which would read as Ordering refusing the customer.
        string authorization = turn.Current
            ?? throw new InvalidOperationException(
                "TurnCredentialHandler found no credential; it serves a turn's call or a scan's opening (ADR-365).");

        // Set rather than added, because a retried attempt runs this handler again on the same request.
        request.Headers.Remove(HeaderNames.Authorization);
        request.Headers.TryAddWithoutValidation(HeaderNames.Authorization, authorization);

        return base.SendAsync(request, cancellationToken);
    }
}
