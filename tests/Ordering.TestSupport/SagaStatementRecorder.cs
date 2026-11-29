using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ordering.TestSupport;

/// <summary>
/// Each async reader or non-query command naming the saga's table or MassTransit's outbox table, with the
/// isolation level of its transaction, so a test reads ADR-112's locks from the statements the host sent.
/// </summary>
public sealed class SagaStatementRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<SagaStatement> _statements = new();
    private readonly ConcurrentQueue<Guid> _loaded = new();

    public IReadOnlyCollection<SagaStatement> Statements => _statements;

    /// <summary>Each correlation id the repository's hinted load has run for. Its range lock is held from then to
    /// the commit, so what the load found cannot change under it (ADR-112).</summary>
    public IReadOnlyCollection<Guid> Loaded => _loaded;

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("OrderFulfilmentStates WITH (UPDLOCK", StringComparison.Ordinal))
        {
            foreach (DbParameter parameter in command.Parameters)
            {
                if (parameter.Value is Guid id)
                    _loaded.Enqueue(id);
            }
        }

        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    private void Record(DbCommand command)
    {
        // MassTransit's table is singular and §9.4's plural, so the bracket is what tells them apart.
        if (command.CommandText.Contains("OrderFulfilmentStates", StringComparison.Ordinal) ||
            command.CommandText.Contains("[OutboxMessage]", StringComparison.Ordinal))
        {
            _statements.Enqueue(new SagaStatement(command.CommandText, command.Transaction?.IsolationLevel));
        }
    }
}

/// <summary>One command's text, and the level of its transaction, or null outside one.</summary>
public sealed record SagaStatement(string Text, IsolationLevel? IsolationLevel);
