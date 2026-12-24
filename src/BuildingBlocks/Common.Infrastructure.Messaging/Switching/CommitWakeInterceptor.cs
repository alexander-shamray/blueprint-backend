using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Common.Infrastructure.Switching;

/// <summary>Raises a worker's <see cref="PassSignal"/> once a save that left it work is durable: at the commit of
/// the transaction that holds it, or at the save where none is open (ADR-228).</summary>
/// <remarks>One instance serves every context of the host, so what a context has saved is kept against that
/// context. A transaction that ends without committing raises nothing, and the next one a context starts forgets
/// what the last saved, so §6.3's retry cannot wake the worker for an attempt that rolled back.</remarks>
public abstract class CommitWakeInterceptor(PassSignal signal) : DbTransactionInterceptor, ISaveChangesInterceptor
{
    private readonly ConditionalWeakTable<DbContext, Note> _notes = [];

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        NoteSaving(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        NoteSaving(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        NoteSaved(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        NoteSaved(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) => NoteUnsaved(eventData.Context);

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        NoteUnsaved(eventData.Context);
        return Task.CompletedTask;
    }

    public void SaveChangesCanceled(DbContextEventData eventData) => NoteUnsaved(eventData.Context);

    public Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        NoteUnsaved(eventData.Context);
        return Task.CompletedTask;
    }

    public override DbTransaction TransactionStarted(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result)
    {
        Forget(eventData.Context);
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override DbTransaction TransactionUsed(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result)
    {
        Forget(eventData.Context);
        return result;
    }

    public override ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        RaiseIfStaged(eventData.Context);

    public override Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        RaiseIfStaged(eventData.Context);
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        Forget(eventData.Context);

    public override Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    private void NoteSaving(DbContext? context)
    {
        if (context is not null)
            _notes.GetOrCreateValue(context).Saving = Undetected(context);
    }

    private void NoteSaved(DbContext? context)
    {
        if (context is null || !_notes.TryGetValue(context, out Note? note) || !note.Saving)
            return;

        note.Saving = false;

        if (context.Database.CurrentTransaction is null)
            signal.Raise();
        else
            note.Staged = true;
    }

    private void NoteUnsaved(DbContext? context)
    {
        if (context is not null && _notes.TryGetValue(context, out Note? note))
            note.Saving = false;
    }

    private void Forget(DbContext? context)
    {
        if (context is not null && _notes.TryGetValue(context, out Note? note))
            note.Staged = false;
    }

    private void RaiseIfStaged(DbContext? context)
    {
        if (context is null || !_notes.TryGetValue(context, out Note? note) || !note.Staged)
            return;

        note.Staged = false;
        signal.Raise();
    }

    /// <summary>Whether the save about to run leaves the worker a row it can take at once.</summary>
    /// <remarks>Read with change detection off, so an implementation that looks for a modified row detects that
    /// entry's changes itself; an added row needs none (ADR-228).</remarks>
    protected abstract bool LeavesWork(ChangeTracker tracker);

    private bool Undetected(DbContext context)
    {
        ChangeTracker tracker = context.ChangeTracker;
        bool detects = tracker.AutoDetectChangesEnabled;

        // Reading the entries must not run the change detection the save is about to run itself.
        tracker.AutoDetectChangesEnabled = false;

        try
        {
            return LeavesWork(tracker);
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = detects;
        }
    }

    private sealed class Note
    {
        public bool Saving { get; set; }

        public bool Staged { get; set; }
    }
}
