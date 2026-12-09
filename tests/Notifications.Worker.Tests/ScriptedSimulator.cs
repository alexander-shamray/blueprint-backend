using WireMock.Server;
using WireMock.Settings;

namespace Notifications.Worker.Tests;

/// <summary>One WireMock.Net server loaded with a Compose simulator's own mappings (§12.7).</summary>
public abstract class ScriptedSimulator : IDisposable
{
    private readonly string _mappings;

    protected ScriptedSimulator(string unit)
    {
        _mappings = Path.Combine(RepositoryRoot.Locate(), "deploy", "compose", unit, "mappings");

        // Loopback, not WireMock's default of every interface, which a workstation firewall stops to ask about.
        Server = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
        Reset();
    }

    public WireMockServer Server { get; }

    public string BaseUrl => Server.Urls[0] + "/";

    /// <summary>The simulator's files alone: no stub another test added, and no request it made.</summary>
    public void Reset()
    {
        Server.ResetLogEntries();
        Server.ResetMappings();
        Server.ReadStaticMappings(_mappings);
    }

    public void Dispose()
    {
        Server.Stop();
        GC.SuppressFinalize(this);
    }
}

/// <summary>FCM, Google's token endpoint and APNs.</summary>
public sealed class PushSimulator() : ScriptedSimulator("push-simulator");

/// <summary>The SMS provider's neutral protocol.</summary>
public sealed class SmsSimulator() : ScriptedSimulator("sms-simulator");

/// <summary>A second SMS provider on the same protocol and scripts, to fall back to (ADR-295).</summary>
public sealed class SmsFallbackSimulator() : ScriptedSimulator("sms-simulator");
