using System.Data.Common;
using System.Diagnostics;

namespace Common.TestSupport;

/// <summary>One run of a piece of code, stopped at one of the steps it takes outside its own process.</summary>
/// <remarks>A step is a statement or a commit, which SqlClient announces before it sends one for EF or for Dapper, or
/// what a test names with <see cref="Step"/>. Nothing lasting happens between two, so a stop before each is a stop
/// after each as well.</remarks>
public sealed class StepRun
{
    private const string CommandBefore = "Microsoft.Data.SqlClient.WriteCommandBefore";

    private const string CommitBefore = "Microsoft.Data.SqlClient.WriteTransactionCommitBefore";

    /// <summary>More than any run that passes another takes, on a loaded runner too.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private static readonly AsyncLocal<StepRun?> Current = new();

    private readonly Lock _gate = new();

    private readonly List<string> _taken = [];

    private readonly int _at;

    private readonly Func<Task>? _between;

    private readonly TimeSpan? _patience;

    private bool _isStopped;

    private Task? _overtaking;

    // For the life of the process; outside a run it costs one read of Current for each statement.
    static StepRun() => DiagnosticListener.AllListeners.Subscribe(new Listeners());

    private StepRun(int at, Func<Task>? between = null, TimeSpan? patience = null)
    {
        _at = at;
        _between = between;
        _patience = patience;
    }

    /// <summary>The run the calling code is in, for a test to hand to what a transport starts; null outside
    /// one.</summary>
    public static StepRun? Running => Current.Value;

    /// <summary>The steps the run got to take, in order.</summary>
    public IReadOnlyList<string> Taken => _taken;

    /// <summary>The step it was stopped before; null where it ended first.</summary>
    public string? StoppedBefore { get; private set; }

    /// <summary>What the run threw, its own stop included; null where it returned.</summary>
    public Exception? Fault { get; private set; }

    /// <summary>Runs it as a process that dies before step <paramref name="at"/>: every later step throws too, so no
    /// <c>catch</c> or <c>finally</c> of the code tidies up.</summary>
    public static Task<StepRun> StopAsync(int at, Func<Task> work) => RunAsync(new StepRun(at), work);

    /// <summary>Runs it as a process that stalls before step <paramref name="at"/> while
    /// <paramref name="between"/> happens, and then goes on.</summary>
    /// <param name="patience">Where a lock the stalled run holds may block <paramref name="between"/>: how long to wait
    /// for it before going on, with both under way. Null waits until it has ended.</param>
    public static Task<StepRun> StallAsync(
        int at,
        Func<Task> work,
        Func<Task> between,
        TimeSpan? patience = null) =>
        RunAsync(new StepRun(at, between, patience), work);

    /// <summary>Makes the code under this call take its steps in this run, for work a transport starts.</summary>
    public async Task WithinAsync(Func<Task> work)
    {
        Current.Value = this;
        await work();
    }

    /// <summary>A step no SQL statement announces; outside a run it does nothing.</summary>
    public static void Step(string name) => Current.Value?.Take(name);

    public override string ToString() =>
        $"stopped before [{StoppedBefore ?? "nothing"}] after [{string.Join("; ", _taken)}], fault: {Fault}";

    private static async Task<StepRun> RunAsync(StepRun run, Func<Task> work)
    {
        try
        {
            await run.WithinAsync(work);
        }
        catch (Exception fault)
        {
            run.Fault = fault;
        }

        if (run._overtaking is { } overtaking)
            await overtaking;

        return run;
    }

    private void Take(string name)
    {
        Task? overtaking = null;

        lock (_gate)
        {
            if (_isStopped)
                throw new ProcessStoppedException(name);

            if (_taken.Count == _at && StoppedBefore is null)
            {
                StoppedBefore = name;

                if (_between is null)
                {
                    _isStopped = true;
                    throw new ProcessStoppedException(name);
                }

                // Its steps are its own, not this run's.
                using (ExecutionContext.SuppressFlow())
                    overtaking = _overtaking = Task.Run(_between);
            }

            _taken.Add(name);
        }

        if (overtaking is null || Task.WaitAny([overtaking], _patience ?? Budget) >= 0 || _patience is not null)
            return;

        throw new TimeoutException($"What passes the run at [{name}] has not ended.");
    }

    private sealed class Listeners : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "SqlClientDiagnosticListener")
            {
                value.Subscribe(
                    new Statements(),
                    name => name is CommandBefore or CommitBefore && Current.Value is not null);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class Statements : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == CommitBefore)
                Step("COMMIT");
            else if (value.Key == CommandBefore)
                Step(TextOf(value.Value));
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        private static string TextOf(object? payload) =>
            payload?.GetType().GetProperty("Command")?.GetValue(payload) is DbCommand command
                ? command.CommandText
                : throw new InvalidOperationException("SqlClient no longer says which command it sends.");
    }
}

/// <summary>What a stopped run meets at every step after its last.</summary>
public sealed class ProcessStoppedException(string step) : Exception($"The process stopped before: {step}");
