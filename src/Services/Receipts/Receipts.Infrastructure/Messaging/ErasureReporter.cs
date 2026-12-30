using Common.Contracts.Privacy.V1;
using Receipts.Application.Privacy;

namespace Receipts.Infrastructure.Messaging;

/// <summary>Sends the completion from the consumer's scope, where <see cref="HeldSends"/> holds it.</summary>
/// <remarks>A send lost between commit and release is silence, which an overdue request answers (ADR-094).</remarks>
internal sealed class ErasureReporter(HeldSends sends) : IErasureReporter
{
    // The name Privacy's responder set holds for this service (ADR-092).
    private const string Responder = "receipts";

    public Task ReportAsync(Guid requestId, int count, CancellationToken ct)
    {
        sends.Add(Endpoints.PrivacyCompletionsExchange, new PersonalDataDeleteCompleted(requestId, Responder, count));
        return Task.CompletedTask;
    }
}
