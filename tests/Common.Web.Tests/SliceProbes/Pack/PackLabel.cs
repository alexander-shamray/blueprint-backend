namespace Common.Web.Tests.SliceProbes.Pack;

/// <summary>Names the handler of its own slice, which the rule allows.</summary>
public static class PackLabel
{
    public static int For(int boxes) => PackHandler.Weigh(boxes);
}
