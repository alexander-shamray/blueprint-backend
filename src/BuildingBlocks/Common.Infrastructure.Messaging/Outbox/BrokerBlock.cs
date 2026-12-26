namespace Common.Infrastructure.Outbox;

/// <summary>Whether one pass has found the broker blocked, shared by the rows it delivers side by side.</summary>
internal sealed class BrokerBlock(bool raised)
{
    private volatile bool _raised = raised;

    public bool Raised => _raised;

    public void Raise() => _raised = true;
}
