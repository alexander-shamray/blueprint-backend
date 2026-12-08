using System.Runtime.CompilerServices;

/// <summary>Linked into every test project by <c>Directory.Build.props</c>, for the hosts it builds.</summary>
internal static class ExporterTimeout
{
    private const string Key = "OTEL_EXPORTER_OTLP_TIMEOUT";

    // 200 ms, or a host's disposal flushes logs and spans for ten seconds to a collector no test runs.
    [ModuleInitializer]
    internal static void Shorten()
    {
        if (Environment.GetEnvironmentVariable(Key) is null)
            Environment.SetEnvironmentVariable(Key, "200");
    }
}
