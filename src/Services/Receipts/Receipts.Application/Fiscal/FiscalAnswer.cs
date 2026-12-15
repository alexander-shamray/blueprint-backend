using Receipts.Domain.Documents;

namespace Receipts.Application.Fiscal;

/// <summary>The fiscal channel's answer to a <see cref="FiscalRequest"/>.</summary>
public abstract record FiscalAnswer
{
    private FiscalAnswer() { }

    public sealed record Issued(FiscalRecord Record) : FiscalAnswer;

    public sealed record Refused(string Reason) : FiscalAnswer;
}
