namespace PspSimulator;

/// <summary>The process: the real environment and console, and nothing the tests cannot reach without them.</summary>
/// <remarks>Not top-level statements, whose global <c>Program</c> would clash with Payments' own (§12.4).</remarks>
internal static class EntryPoint
{
    private static Task<int> Main(string[] args) =>
        SimulatorCommand.RunAsync(
            args,
            Environment.GetEnvironmentVariable,
            Console.Out,
            Console.Error,
            CancellationToken.None);
}
