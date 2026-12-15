using Common.Application;
using Receipts.Domain.Documents;

namespace Receipts.Application.Fiscal.RecordReceiptOutcome;

/// <summary>What became of one leased receipt, a command so that §6.3 opens the unit its event commits in.</summary>
/// <param name="Lease">The claim's; an answer that outlived it is dropped, as a later pass asks again.</param>
/// <param name="Answer">Null once the channel has been asked for as long as this service asks.</param>
public sealed record RecordReceiptOutcomeCommand(ReceiptId ReceiptId, DateTimeOffset Lease, FiscalAnswer? Answer)
    : ICommand<Result>;
