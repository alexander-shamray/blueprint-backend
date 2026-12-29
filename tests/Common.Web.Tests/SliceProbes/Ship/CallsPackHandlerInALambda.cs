using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

/// <summary>Names the handler only in the type the compiler makes of a lambda.</summary>
public static class CallsPackHandlerInALambda
{
    public static int Total(IEnumerable<int> boxes) => boxes.Sum(box => PackHandler.Weigh(box));
}
