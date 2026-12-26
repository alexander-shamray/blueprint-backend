namespace Common.Infrastructure.Outbox;

/// <summary>The broker did not take a message within <see cref="BrokerDeadline.Limit"/>, so its outbox row is handed
/// back uncharged rather than failed (§9.4).</summary>
public sealed class BrokerBlockedException : Exception
{
    private const string Text =
        "The broker did not take the message in time, so it is taken to be blocking publishers or unreachable.";

    public BrokerBlockedException()
        : base(Text)
    {
    }

    public BrokerBlockedException(Exception innerException)
        : base(Text, innerException)
    {
    }
}
