using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Common.Infrastructure.Switching;

/// <summary>Which of this host's endpoints an operator switched off, so §13.6's QueueWithoutConsumer leaves their
/// queues out.</summary>
/// <remarks>Built by <c>ConnectOperatorSwitch</c>, since a gauge exists once built and nothing else asks for
/// this one (ADR-113).</remarks>
public sealed class OperatorSwitchMetrics
{
    /// <summary><c>MessagingMetrics</c>' meter, so §13.2 exports it for any host.</summary>
    public const string MeterName = "Commerce.Messaging";

    // CA1848 (ADR-019), as OutboxMetrics does.
    private static readonly Action<ILogger, Exception?> GaugeReadFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(GaugeReadFailed)),
            "Switched-off gauge read failed. This collection omits it, see OperatorSwitchMetrics.");

    public OperatorSwitchMetrics(
        IMeterFactory factory,
        OperatorSwitches switches,
        ILogger<OperatorSwitchMetrics> logger)
    {
        Meter meter = factory.Create(MeterName);

        meter.CreateObservableGauge(
            "messaging.endpoint.switched_off",
            () => SwitchedOff(switches, logger),
            unit: "{endpoint}",
            description: "One for each receive endpoint this host's operator switch holds off, by queue.");
    }

    /// <summary>Endpoints and not every name that is off, since a worker's name is no queue. Contained, since the
    /// collector abandons its pass on an exception (§13.6).</summary>
    private static List<Measurement<long>> SwitchedOff(OperatorSwitches switches, ILogger logger)
    {
        try
        {
            return
            [
                .. switches.Endpoints
                    .Where(switches.IsOff)
                    .Select(queue => new Measurement<long>(1, new KeyValuePair<string, object?>("queue", queue))),
            ];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            GaugeReadFailed(logger, exception);
            return [];
        }
    }
}
