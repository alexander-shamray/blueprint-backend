namespace ErpSimulator;

/// <summary>The process: the environment, and the machine's clock.</summary>
/// <remarks>Not top-level statements, whose <c>Program</c> is in the global namespace (§4.2).</remarks>
internal static class EntryPoint
{
    private static Task Main(string[] args) => ErpSimulatorApp.Build(args, TimeProvider.System).RunAsync();
}
