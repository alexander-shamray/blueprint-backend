namespace Receipts.Domain.Documents;

public enum ReceiptState
{
    /// <summary>Due, and not yet issued.</summary>
    Pending,

    Issued,

    /// <summary>For a person: the fiscal channel refused the content, and would again (ADR-357).</summary>
    Refused,

    /// <summary>For a person: the fiscal channel gave no answer for as long as it is asked (ADR-357).</summary>
    Abandoned
}
