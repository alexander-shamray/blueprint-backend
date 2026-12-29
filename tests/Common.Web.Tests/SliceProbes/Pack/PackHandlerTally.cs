namespace Common.Web.Tests.SliceProbes.Pack;

/// <summary>Not a handler, though its name begins with one's.</summary>
public static class PackHandlerTally
{
    public static int Next(int tally) => tally + 1;
}
