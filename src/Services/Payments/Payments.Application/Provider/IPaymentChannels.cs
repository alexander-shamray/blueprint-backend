namespace Payments.Application.Provider;

/// <summary>The providers this host can reach, each a named registration of the port (ADR-233).</summary>
public interface IPaymentChannels
{
    /// <summary>The channel a new intent is opened on.</summary>
    string Default { get; }

    /// <exception cref="UnknownPaymentChannelException">No channel of that name is configured.</exception>
    IPaymentProvider For(string channel);
}
