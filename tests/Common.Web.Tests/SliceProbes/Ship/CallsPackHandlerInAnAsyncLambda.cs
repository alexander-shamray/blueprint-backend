using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

/// <summary>The reference NetArchTest does not see (§4.2), so the rule leaves it out.</summary>
public static class CallsPackHandlerInAnAsyncLambda
{
    public static Func<int, Task<int>> Weigher() => async box =>
    {
        await Task.Yield();
        return PackHandler.Weigh(box);
    };
}
