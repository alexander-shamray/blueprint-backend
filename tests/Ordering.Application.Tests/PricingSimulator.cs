namespace Ordering.Application.Tests;

/// <summary>The simulator's mappings where Compose mounts them from (§14.1), so tests load the same stubs.</summary>
internal static class PricingSimulator
{
    public static string Mappings() =>
        Path.Combine(RepositoryRoot(), "deploy", "compose", "pricing-simulator", "mappings");

    /// <summary>The directory holding <c>Platform.slnx</c>, walked up to from the test's own output.</summary>
    public static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }
}
