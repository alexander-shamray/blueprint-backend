using System.Net.Security;
using Common.Contracts;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Transport;
using Dapper;
using MassTransit;
using Microsoft.Data.SqlClient;

namespace BffReplay;

/// <summary>ADR-051's rebuild: every source answers, then an optional reset, then its events are replayed.</summary>
public static class Replay
{
    /// <summary>The BFF's queue for all but the three below, held equal to the host's constant by its suite.</summary>
    public const string Queue = "bff-order-events";

    /// <summary>ADR-329's queue for the packings, held to the host's the same way.</summary>
    public const string PackingsQueue = "bff-packing-events";

    /// <summary>ADR-335's queue for the proposals and their ends, and for ADR-416's held price, held to the
    /// host's the same way.</summary>
    public const string AmendmentsQueue = "bff-amendment-events";

    /// <summary>ADR-366's queue for the issued receipts, held to the host's the same way.</summary>
    public const string ReceiptsQueue = "bff-receipt-events";

    /// <summary>All four, whose inbox rows a reset deletes and a repair reads.</summary>
    public static readonly IReadOnlyList<string> Queues = [Queue, PackingsQueue, AmendmentsQueue, ReceiptsQueue];

    /// <summary>How long the broker has to answer before anything is deleted.</summary>
    public static readonly TimeSpan BrokerDeadline = TimeSpan.FromSeconds(30);

    public static async Task<ReplayReport> RunAsync(
        ReplaySettings settings,
        bool reset,
        TextWriter output,
        TimeSpan brokerDeadline,
        CancellationToken ct)
    {
        MessageTypeMap types = new([typeof(IIntegrationEvent).Assembly]);
        OutboxJson json = new([]);
        List<SqlConnection> sources = [];
        List<DateTimeOffset> cutoffs = [];
        List<string> unread = [];
        Uri broker = new(settings.Broker);
        IBusControl bus = Bus.Factory.CreateUsingRabbitMq(cfg => cfg.Host(
            broker,
            host =>
            {
                // As each host's bus does: MassTransit reads TLS from the port and trusts any chain (ADR-079).
                if (TransportSecurity.IsTls(broker))
                    host.UseSsl(ssl => ssl.EnforcePolicyErrors(SslPolicyErrors.RemoteCertificateChainErrors));
            }));
        bool started = false;

        try
        {
            // The BFF's database answers first, so neither a repair nor a reset meets it broken mid-run.
            await using (SqlConnection bff = new(settings.Bff))
            {
                await bff.OpenAsync(ct);
                await bff.ExecuteAsync(new CommandDefinition(ProjectionReset.ProbeSql, cancellationToken: ct));
            }

            // Every source answers before the reset, so a reset never precedes a read that cannot run.
            foreach (PublisherConnection source in settings.Publishers)
            {
                SqlConnection connection = new(source.ConnectionString);
                sources.Add(connection);
                await connection.OpenAsync(ct);
                await connection.ExecuteAsync(
                    new CommandDefinition(OutboxRows.ProbeSql(source.Publisher), cancellationToken: ct));

                // Each publisher's own clock, as it stamps ProcessedAt; later rows are live traffic the BFF receives.
                cutoffs.Add(
                    await connection.ExecuteScalarAsync<DateTimeOffset>(
                        new CommandDefinition(OutboxRows.CutoffSql, cancellationToken: ct)));

                // The map is the contracts' alone, so a name it cannot resolve is one the replay would skip unseen.
                IReadOnlyList<StoredName> stored = await OutboxRows.NamesAsync(
                    connection,
                    source.Publisher,
                    cutoffs[^1],
                    ct);
                foreach (StoredName name in stored)
                {
                    if (!Resolves(types, name.Name))
                        unread.Add($"{source.Publisher.Name}: {name.Name} ({name.Total} row(s))");
                }
            }

            if (unread.Count > 0)
            {
                string names = string.Join("; ", unread);
                if (reset)
                {
                    throw new InvalidOperationException(
                        "The window holds rows stored under names the contracts do not carry, and the tool cannot " +
                        "tell whether one is an event it replays, so a reset could delete facts it cannot resend. " +
                        $"Unread: {names}. A rename or a retired contract version leaves such rows until " +
                        "retention purges them. Nothing was deleted or sent.");
                }

                await output.WriteLineAsync(
                    $"Not replayed, stored under names the contracts do not carry: {names}.");
            }

            started = await StartAsync(bus, settings.Broker, brokerDeadline, ct);

            Dictionary<string, ISendEndpoint> endpoints = [];
            foreach (string queue in Queues)
                endpoints[queue] = await bus.GetSendEndpoint(new Uri($"queue:{queue}"));

            if (reset)
            {
                // A row that cannot be decoded fails here, since the same row after the delete would fail every rerun.
                for (int i = 0; i < settings.Publishers.Count; i++)
                {
                    Publisher publisher = settings.Publishers[i].Publisher;
                    string[] names = [.. ReplayedEvents.PublishedBy(publisher).Select(types.NameOf)];

                    IAsyncEnumerable<OutboxRow> rows = OutboxRows.ReadAsync(sources[i], publisher, names, cutoffs[i]);
                    await foreach (OutboxRow row in rows.WithCancellation(ct))
                        ReplayPayload.Read(row, types, json);
                }

                await ProjectionReset.RunAsync(settings.Bff, settings.Broker, ct);
                await output.WriteLineAsync(
                    $"Reset: the order rows and the inbox rows of {string.Join(" and ", Queues)} are deleted.");
            }

            // A copy the inbox would drop is not sent, so the report says how much of the window was already applied.
            HashSet<Guid> handled = reset ? [] : await ProjectionReset.HandledAsync(settings.Bff, settings.Broker, ct);
            ReplayReport report = new();

            for (int i = 0; i < settings.Publishers.Count; i++)
            {
                Publisher publisher = settings.Publishers[i].Publisher;
                string[] names = [.. ReplayedEvents.PublishedBy(publisher).Select(types.NameOf)];

                await foreach (OutboxRow row in OutboxRows
                    .ReadAsync(sources[i], publisher, names, cutoffs[i])
                    .WithCancellation(ct))
                {
                    if (handled.Contains(row.MessageId))
                    {
                        report.Skipped();
                        continue;
                    }

                    IIntegrationEvent message = ReplayPayload.Read(row, types, json);

                    // To the queue that binds it and no exchange, which the grant would refuse in any case (ADR-036).
                    await endpoints[ReplayedEvents.QueueOf(message.GetType())].Send(
                        message,
                        message.GetType(),
                        c =>
                        {
                            c.MessageId = row.MessageId;
                            c.CorrelationId = row.CorrelationId;
                        },
                        ct);

                    report.Sent(publisher, row.MessageType, row);
                }

                await output.WriteLineAsync(report.Describe(publisher));
            }

            foreach ((string type, int count) in report.SentByType)
                await output.WriteLineAsync($"  {type}: {count}");

            if (!reset)
                await output.WriteLineAsync($"Skipped {report.SkippedCount} event(s) the BFF's inbox had handled.");

            return report;
        }
        finally
        {
            if (started)
                await bus.StopAsync(CancellationToken.None);

            foreach (SqlConnection connection in sources)
                await connection.DisposeAsync();
        }
    }

    private static bool Resolves(MessageTypeMap types, string name)
    {
        try
        {
            types.Resolve(name);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Bounded, so an unreachable broker refuses the run here rather than retrying behind a deleted projection.
    private static async Task<bool> StartAsync(
        IBusControl bus,
        string broker,
        TimeSpan deadline,
        CancellationToken ct)
    {
        string host = new Uri(broker).Host;

        try
        {
            using CancellationTokenSource answered = CancellationTokenSource.CreateLinkedTokenSource(ct);
            answered.CancelAfter(deadline);
            await bus.StartAsync(answered.Token);
        }
        catch (Exception exception) when (
            exception is RabbitMqConnectionException ||
            (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // The type is named and the inner exception is not carried: a fault's text can print the address, and
            // the address holds the account's credential.
            throw new InvalidOperationException(
                $"The broker at {host} did not answer within {deadline} ({exception.GetType().Name}), so nothing " +
                "was deleted or sent.");
        }

        BusHealthStatus health = await bus.WaitForHealthStatus(BusHealthStatus.Healthy, deadline);
        if (health != BusHealthStatus.Healthy)
        {
            await bus.StopAsync(CancellationToken.None);
            throw new InvalidOperationException(
                $"The broker at {host} did not answer within {deadline} (the bus reads {health}), so nothing " +
                "was deleted or sent.");
        }

        return true;
    }
}
