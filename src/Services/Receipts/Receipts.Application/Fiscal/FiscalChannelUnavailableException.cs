namespace Receipts.Application.Fiscal;

/// <summary>A fault of the fiscal channel and no answer, so the receipt waits and is asked for again.</summary>
public sealed class FiscalChannelUnavailableException : Exception
{
    public FiscalChannelUnavailableException() { }

    public FiscalChannelUnavailableException(string message) : base(message) { }

    public FiscalChannelUnavailableException(string message, Exception? innerException)
        : base(message, innerException) { }
}
