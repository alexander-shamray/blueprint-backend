namespace Payments.Application.Provider;

/// <summary>A call its channel's open circuit refused unsent: the message waits, and other channels' go on.</summary>
/// <remarks>Redelivered rather than retried in memory, so it holds no endpoint slot (ADR-247).</remarks>
public sealed class PaymentChannelCircuitOpenException(string channel, Exception innerException)
    : PaymentProviderUnavailableException($"Payment channel '{channel}' has an open circuit.", innerException)
{
    public string Channel { get; } = channel;
}
