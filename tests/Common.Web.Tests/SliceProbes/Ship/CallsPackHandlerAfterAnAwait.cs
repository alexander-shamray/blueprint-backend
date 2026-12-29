using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

/// <summary>Names the handler only in the type the compiler makes of an async method.</summary>
public static class CallsPackHandlerAfterAnAwait
{
    public static async Task<int> TotalAsync(int boxes)
    {
        await Task.Yield();
        return PackHandler.Weigh(boxes);
    }
}
