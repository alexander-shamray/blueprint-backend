namespace Receipts.TestSupport;

/// <summary>The fiscal channel's mappings where Compose mounts them from (§14.1), so tests load the same stubs.
/// </summary>
public static class SimulatorMappings
{
    public static string Directory() =>
        Path.Combine(RepositoryRoot(), "deploy", "compose", "receipt-simulator", "mappings");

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
