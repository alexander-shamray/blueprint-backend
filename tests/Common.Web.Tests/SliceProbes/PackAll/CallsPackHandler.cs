using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.PackAll;

/// <summary>Another slice, whose namespace begins with the first one's.</summary>
public static class CallsPackHandler
{
    public static int Total(int boxes) => PackHandler.Weigh(boxes);
}
