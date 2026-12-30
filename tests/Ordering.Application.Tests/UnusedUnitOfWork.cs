using Common.Application;

namespace Ordering.Application.Tests;

/// <summary>For a handler whose path here writes no raw statement, so one that does fails its test.</summary>
internal sealed class UnusedUnitOfWork : IUnitOfWork
{
    public bool HasActiveTransaction => true;

    public int ModifiedAggregateCount => 0;

    public Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<int> SaveChangesAsync(CancellationToken ct) => throw new NotSupportedException();

    public Task ExecuteRawAsync(string sql, object parameters, CancellationToken ct) =>
        throw new NotSupportedException();
}
