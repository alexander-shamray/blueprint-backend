using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

public sealed class HoldsPackHandler(PackHandler pack)
{
    public string Name => pack.ToString()!;
}
