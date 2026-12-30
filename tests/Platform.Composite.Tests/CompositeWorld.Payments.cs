using Payments.TestSupport;

namespace Platform.Composite.Tests;

/// <summary>What Payments reads that no Compose unit gives it here.</summary>
public sealed partial class CompositeWorld
{
    partial void AddPayments(List<(string Host, string Key, string Value)> settings)
    {
        string provider = Simulator(SimulatorMappings.Directory());

        // Both hosts name the channel: the worker asks the provider too (ADR-252).
        foreach (string host in (string[])["payments-api", "payments-worker"])
        {
            settings.Add((host, "Payments:DefaultChannel", "default"));
            settings.Add((host, "Payments:Channels:default:BaseUrl", provider));
            settings.Add((host, "Payments:Channels:default:ApiKey", LocalPassword("psp")));
        }
    }
}
