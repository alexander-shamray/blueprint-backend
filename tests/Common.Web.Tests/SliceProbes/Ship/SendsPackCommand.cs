using Common.Application;
using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

/// <summary>Reaches the other slice through its message and a type that is no handler, both allowed.</summary>
public sealed class SendsPackCommand(IDispatcher dispatcher)
{
    public int Tally { get; private set; }

    public Task<Result> SendAsync(CancellationToken ct)
    {
        Tally = PackHandlerTally.Next(Tally);
        return dispatcher.SendAsync(new PackCommand(), ct);
    }
}
