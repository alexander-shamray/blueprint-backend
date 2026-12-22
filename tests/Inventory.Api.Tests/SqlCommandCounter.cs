using System.Diagnostics;

namespace Inventory.Api.Tests;

/// <summary>Counts the commands SqlClient sends for one act, Dapper's and EF Core's alike.</summary>
internal sealed class SqlCommandCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    private const string Listener = "SqlClientDiagnosticListener";
    private const string Sent = "Microsoft.Data.SqlClient.WriteCommandBefore";

    // The listener is the process's, so another host's commands reach it too.
    private static readonly AsyncLocal<SqlCommandCounter?> Current = new();

    private IDisposable? _subscription;
    private int _count;

    public static async Task<int> CountAsync(Func<Task> act)
    {
        var counter = new SqlCommandCounter();
        using IDisposable listeners = DiagnosticListener.AllListeners.Subscribe(counter);
        Current.Value = counter;

        try
        {
            await act();
        }
        finally
        {
            Current.Value = null;
            counter._subscription?.Dispose();
        }

        return Volatile.Read(ref counter._count);
    }

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == Listener)
            _subscription = value.Subscribe(this, name => name == Sent);
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Key == Sent && Current.Value == this)
            Interlocked.Increment(ref _count);
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}
