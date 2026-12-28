using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Common.Assistant.Tools;

namespace Common.Assistant;

/// <summary>
/// One conversation and its loop (AI assistant design §7). A turn builds the request in cache order, streams one
/// provider round, runs every tool the round asked for, adds all their results as one message and goes round again
/// until the turn ends.
/// </summary>
public sealed class AssistantSession : IDisposable
{
    private const int MaxSilentRounds = 2;

    private readonly Lock gate = new();
    private readonly AssistantCore core;
    private readonly ToolRegistry registry;
    private readonly IReadOnlyList<CatalogueEntry> catalogue;
    // The history is append-only, and it is always one a provider accepts: a round that asked for tools is followed by
    // a result for every call, an error result where the call never ran (a cancel, the step limit), so the next turn
    // can build on it.
    private readonly List<HistoryMessage> history = [];
    private readonly List<ConversationItem> items = [];
    private readonly Dictionary<string, (ClientToolCallEvent Call, TaskCompletionSource<ToolOutcome> Answer)> pending =
        new(StringComparer.Ordinal);
    private readonly EventLog log;
    private bool closed;
    private CancellationTokenSource? turn;
    private string locale;
    // As text, since a parsed object the host has read holds a node for every member (ADR-395).
    private byte[] hostOptions;
    private Usage total = Usage.None;
    private long contextTokens;
    private long held;
    private int clientTimeouts;

    internal AssistantSession(
        string id,
        Caller caller,
        OpenConversation opened,
        ToolRegistry registry,
        AssistantCore core)
    {
        Id = id;
        Caller = caller;
        this.core = core;
        this.registry = registry;
        catalogue = opened.Catalogue;
        locale = opened.Locale;
        hostOptions = JsonSerializer.SerializeToUtf8Bytes(opened.HostOptions ?? []);
        held = registry.ClientChars
            + catalogue.Sum(e => (long)e.Id.Length + e.Label.Length + e.Where.Length + e.Help.Length)
            + hostOptions.Length;
        log = new EventLog(core.Limits.EventRing);
        LastActive = core.Time.GetUtcNow();
    }

    public string Id { get; }

    public Caller Caller { get; }

    public DateTimeOffset LastActive { get; private set; }

    /// <summary>What this conversation holds, as <see cref="AssistantLimits.CallerHistoryChars"/> counts it.</summary>
    internal long Held => Interlocked.Read(ref held);

    public bool Running
    {
        get
        {
            lock (gate)
            {
                return turn is not null;
            }
        }
    }

    /// <summary>
    /// The history as the provider is sent it, for tests and adapters' recordings; nothing outside the core edits it.
    /// </summary>
    public IReadOnlyList<HistoryMessage> History
    {
        get
        {
            lock (gate)
            {
                return [.. history];
            }
        }
    }

    /// <summary>
    /// Starts a turn; false when one is already running, or the conversation is gone, which <see cref="Start"/> tells
    /// apart.
    /// </summary>
    public bool TryStart(StartTurn request) => Start(request) == TurnStart.Started;

    /// <summary>
    /// Starts a turn, or says why it did not. A turn past a budget holds none of its text and ends with <c>budget</c>
    /// at once, so a conversation at its budget grows no further. A blank locale changes nothing.
    /// </summary>
    public TurnStart Start(StartTurn request)
    {
        lock (gate)
        {
            if (Refused() is { } refusedNow)
            {
                return refusedNow;
            }
        }

        // Between two holds of the lock, since the store's is taken before a session's; a start refused above makes
        // no room.
        bool full = Full();

        lock (gate)
        {
            if (Refused() is { } refusedLater)
            {
                return refusedLater;
            }

            if (!full)
            {
                // The host's redactor runs before anything changes, so one that throws leaves the conversation as it
                // was rather than holding a turn with no loop behind it.
                string turnLocale = string.IsNullOrWhiteSpace(request.Locale) ? locale : request.Locale;
                UserMessage message = new(
                    core.Redactor.Redact(Prompt.Turn(request.Text, request.Context, turnLocale), Caller));

                byte[] turnOptions = request.HostOptions is { } sent
                    ? JsonSerializer.SerializeToUtf8Bytes(sent)
                    : hostOptions;

                locale = turnLocale;
                Interlocked.Add(ref held, turnOptions.Length - hostOptions.Length);
                hostOptions = turnOptions;
                items.Add(new OperatorItem(request.Text));
                Interlocked.Add(ref held, request.Text.Length);
                Append(message);
            }

            turn = new CancellationTokenSource();
            LastActive = core.Time.GetUtcNow();

            CancellationToken token = turn.Token;
            _ = Task.Run(() => RunAsync(full, token), CancellationToken.None);

            return TurnStart.Started;
        }
    }

    // Closed first: a conversation forgotten while its last turn ran has no turn to wait for.
    private TurnStart? Refused() =>
        closed ? TurnStart.Closed : turn is not null ? TurnStart.Running : null;

    /// <summary>Hands a client tool call its result; false when no call of that id is waiting.</summary>
    public bool TryAnswer(ClientToolResult result)
    {
        TaskCompletionSource<ToolOutcome> waiting;

        lock (gate)
        {
            if (!pending.Remove(
                    result.CallId,
                    out (ClientToolCallEvent Call, TaskCompletionSource<ToolOutcome> Answer) call))
            {
                return false;
            }

            waiting = call.Answer;
        }

        // A result that does not say it succeeded is a failure; a host refuses one with no ok before it gets here.
        return waiting.TrySetResult(new ToolOutcome(result.Ok == true, result.Content));
    }

    /// <summary>Ends the running turn, if any; a provider stream in flight is cancelled.</summary>
    public void Cancel()
    {
        CancellationTokenSource? running;

        lock (gate)
        {
            running = turn;
        }

        CancelTurn(running);
    }

    public ConversationView View()
    {
        lock (gate)
        {
            LastActive = core.Time.GetUtcNow();

            return new ConversationView(
                Id,
                [.. items],
                turn is not null,
                log.LastId,
                [.. pending.Values.Select(p => p.Call)]);
        }
    }

    public IAsyncEnumerable<(long Id, AssistantEvent Event)> Events(
        long afterId,
        CancellationToken cancellationToken) =>
        log.Follow(afterId, cancellationToken);

    /// <summary>
    /// Forgets the conversation: its turn is cancelled and every stream of it ends. The turn's own token is disposed by
    /// the turn as it ends, since its loop may still be reading it.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? running;

        lock (gate)
        {
            closed = true;
            running = turn;
        }

        CancelTurn(running);
        log.Close();
    }

    // Called holding no lock: a cancel runs what waits on the token inside itself, and the turn may go on from there
    // to the store's lock, which is taken before a session's.
    private static void CancelTurn(CancellationTokenSource? running)
    {
        try
        {
            running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The turn ended by itself since it was read.
        }
    }

    /// <summary>Forgets the conversation as <see cref="Dispose"/> does, unless a turn is running.</summary>
    internal bool TryForget()
    {
        lock (gate)
        {
            if (turn is not null)
            {
                return false;
            }

            closed = true;
        }

        log.Close();

        return true;
    }

    /// <summary>
    /// Forgets every one of <paramref name="sessions"/> as <see cref="TryForget"/> does, or none when any is running a
    /// turn: each lock is held until all are judged, so a turn cannot start between the check and the close.
    /// </summary>
    internal static bool TryForgetAll(IReadOnlyList<AssistantSession> sessions)
    {
        List<AssistantSession> entered = [];

        try
        {
            foreach (AssistantSession session in sessions)
            {
                session.gate.Enter();
                entered.Add(session);

                if (session.turn is not null)
                {
                    return false;
                }
            }

            foreach (AssistantSession session in entered)
            {
                session.closed = true;
            }
        }
        finally
        {
            foreach (AssistantSession session in entered)
            {
                session.gate.Exit();
            }
        }

        foreach (AssistantSession session in sessions)
        {
            session.log.Close();
        }

        return true;
    }

    private async Task RunAsync(bool refused, CancellationToken cancellationToken)
    {
        // The turn ends when the provider is done, it reaches MaxSteps tool rounds or a budget, the caller
        // cancels, or the provider refuses. Server calls run concurrently, each with a timeout; client calls are
        // emitted and waited for. A turn is running work, not polling: it goes on with no stream open, until it ends.
        Usage used = Usage.None;
        Usage unreported = Usage.None;
        string reason = TurnEndReason.Done;
        string? category = null;
        Exception? failure = null;
        int silentRounds = 0;

        // A turn that ended mid-round left its count behind, and the next turn must not inherit it.
        Interlocked.Exchange(ref clientTimeouts, 0);

        try
        {
            for (int step = 0; ; step++)
            {
                if (step == 0 ? refused : Full())
                {
                    reason = TurnEndReason.Budget;

                    break;
                }

                Round round = new();

                try
                {
                    await StreamAsync(round, cancellationToken);
                }
                finally
                {
                    used += round.Usage;
                    unreported += Billed(round, cancellationToken) ? Unreported(round.Request!) : Usage.None;

                    // A round cut short keeps the text it had; its calls and blocks are dropped with it, since a
                    // provider would refuse a call with no result and a block it never finished.
                    AppendReply(round, complete: round.Stop is not null);
                }

                if (round.Stop == ProviderStop.Refused)
                {
                    reason = TurnEndReason.Refused;
                    category = round.Category;

                    break;
                }

                if (round.Calls.Count == 0)
                {
                    break;
                }

                if (step == core.Limits.MaxSteps)
                {
                    reason = TurnEndReason.MaxSteps;

                    break;
                }

                ToolResult[] results =
                    await Task.WhenAll(round.Calls.Select(call => CallAsync(call, cancellationToken)));

                lock (gate)
                {
                    Append(new ToolResultsMessage(results));
                }

                // A client that lets its calls time out in two rounds running is not there, and a turn left to go on
                // would hold its caller's place against the store's eviction for MaxSteps timeouts.
                silentRounds = Interlocked.Exchange(ref clientTimeouts, 0) > 0 ? silentRounds + 1 : 0;

                if (silentRounds == MaxSilentRounds)
                {
                    reason = TurnEndReason.Error;
                    Emit(new ErrorEvent("client-unresponsive", "The client did not answer its tool calls", 408, null));

                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reason = TurnEndReason.Cancelled;
        }
        catch (Exception e)
        {
            reason = TurnEndReason.Error;
            failure = e;
            Emit(new ErrorEvent("provider-error", "The assistant's provider failed", 502, Detail(e)));
        }

        End(reason, category, used, unreported, failure, refused);
    }

    // Past either budget: the context the provider last read, or what the caller holds once the store has made room.
    private bool Full() =>
        Interlocked.Read(ref contextTokens) >= core.Limits.ConversationTokenBudget ||
        core.Trim(this) >= core.Limits.CallerHistoryChars;

    // Counted as a provider is sent it, which is how Unreported sizes a request.
    private void Append(HistoryMessage message)
    {
        history.Add(message);
        Interlocked.Add(ref held, JsonSerializer.Serialize<object>(message).Length);
    }

    // A round cut short before its usage report, by the caller's cancel or a stream broken after the provider began,
    // was billed with nothing reported. One the provider refused before answering, or that ended whole, was not.
    private static bool Billed(Round round, CancellationToken cancellationToken) =>
        round is { Reported: false, Stop: null, Request: not null } &&
        (round.Heard || cancellationToken.IsCancellationRequested);

    // What a host counting spend charges such a round: input at four characters a token of what was sent, output at
    // the round's bound.
    private static Usage Unreported(TurnRequest request)
    {
        long characters = request.System.Length
            + JsonSerializer.Serialize<object>(request.Tools).Length
            + JsonSerializer.Serialize<object>(request.Catalogue).Length
            + request.History.Sum(message => (long)JsonSerializer.Serialize<object>(message).Length);

        return new Usage(characters / 4, request.MaxOutputTokens, 0);
    }

    private async Task StreamAsync(Round round, CancellationToken cancellationToken)
    {
        TurnRequest request;

        lock (gate)
        {
            request = new TurnRequest(registry.All, core.System, catalogue, [.. history], core.Limits.MaxOutputTokens);
        }

        // A cancel that came before the send leaves the round with no request, so nothing is estimated for it.
        cancellationToken.ThrowIfCancellationRequested();
        round.Request = request;

        await foreach (ProviderEvent value in core.Provider.TurnAsync(request, cancellationToken))
        {
            round.Heard = true;

            switch (value)
            {
                case TextDelta delta when delta.Text.Length > 0:
                    lock (gate)
                    {
                        round.Text.Append(delta.Text);
                        round.Add(delta);
                        Interlocked.Add(ref held, delta.Text.Length);

                        if (round.ReplyAt is int at)
                        {
                            items[at] = new ReplyItem(round.Text.ToString());
                        }
                        else
                        {
                            round.ReplyAt = items.Count;
                            items.Add(new ReplyItem(round.Text.ToString()));
                        }

                        log.Append(new TextEvent(delta.Text));
                    }

                    break;
                case ToolCall call:
                    round.Calls.Add(call);
                    round.Blocks.Add(call);

                    break;
                case Opaque block:
                    round.Blocks.Add(block);

                    break;
                case UsageReport report:
                    round.Reported = true;
                    round.Usage += report.Usage;
                    Interlocked.Exchange(ref contextTokens, report.Usage.Input + report.Usage.Cached);

                    break;
                case RoundEnd end:
                    round.Stop = end.Stop;
                    round.Category = end.Category;

                    break;
            }
        }

        // A round with no end is not a whole reply (RoundEnd's contract): it is cut short, and billed as one.
        if (round.Stop is null)
        {
            throw new IOException("The provider's stream ended before the round did.");
        }
    }

    private void AppendReply(Round round, bool complete)
    {
        lock (gate)
        {
            if (complete && round.Blocks.Count > 0)
            {
                Append(new AssistantMessage([.. round.Blocks]));
            }
            else if (round.Text.Length > 0)
            {
                round.Calls.Clear();
                Append(new AssistantMessage([new TextDelta(round.Text.ToString())]));
            }
        }
    }

    private async Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken)
    {
        ToolSide? side = registry.SideOf(call.Name);
        int at;

        lock (gate)
        {
            at = items.Count;
            items.Add(new ToolItem(call.Id, call.Name, side ?? ToolSide.Server, LabelArgs(call.Input), null));
            log.Append(new ToolStartedEvent(call.Id, call.Name, side ?? ToolSide.Server, LabelArgs(call.Input)));
        }

        ToolOutcome outcome = side switch
        {
            ToolSide.Server => await ServerAsync(call, cancellationToken),
            ToolSide.Client => await ClientAsync(call, cancellationToken),
            _ => new ToolOutcome(false, $"There is no tool named {call.Name}."),
        };

        string content;

        try
        {
            content = Bound(core.Redactor.Redact(outcome.Content, Caller));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The host's redactor failed, not the provider: the result is withheld and the model reads why, so the
            // turn is not ended as a provider error.
            outcome = new ToolOutcome(false, $"{call.Name}'s result could not be redacted, so it is withheld.");
            content = outcome.Content;
        }

        lock (gate)
        {
            items[at] = ((ToolItem)items[at]) with { Ok = outcome.Ok, Result = outcome.Shown };
            Interlocked.Add(ref held, outcome.Shown?.ToJsonString().Length ?? 0);
            log.Append(new ToolFinishedEvent(call.Id, outcome.Ok, outcome.Shown));
        }

        return new ToolResult(call.Id, outcome.Ok, content);
    }

    private async Task<ToolOutcome> ServerAsync(ToolCall call, CancellationToken cancellationToken)
    {
        if (!registry.TryServer(call.Name, out IToolSource? source) || source is null)
        {
            return new ToolOutcome(false, $"There is no tool named {call.Name}.");
        }

        using CancellationTokenSource timeout = new(core.Limits.ServerToolTimeout, core.Time);
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        ToolContext context;

        lock (gate)
        {
            context = new ToolContext(Caller, Id, JsonNode.Parse(hostOptions)!.AsObject());
        }

        try
        {
            return await source.InvokeAsync(call.Name, call.Input, context, linked.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ToolOutcome(
                false,
                $"{call.Name} did not answer within {core.Limits.ServerToolTimeout.TotalSeconds:0} s.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ToolOutcome(false, $"{call.Name} failed: {e.Message}");
        }
    }

    private async Task<ToolOutcome> ClientAsync(ToolCall call, CancellationToken cancellationToken)
    {
        TaskCompletionSource<ToolOutcome> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (gate)
        {
            ClientToolCallEvent asked = new(call.Id, call.Name, call.Input);
            pending[call.Id] = (asked, answer);
            log.Append(asked);
        }

        try
        {
            return await answer.Task.WaitAsync(core.Limits.ClientToolTimeout, core.Time, cancellationToken);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            bool answered;

            // An answer TryAnswer took before this took the gate was told it landed: it is the outcome, not the miss.
            lock (gate)
            {
                answered = !pending.Remove(call.Id);
            }

            if (answered)
            {
                return await answer.Task;
            }

            if (e is OperationCanceledException)
            {
                throw;
            }

            Interlocked.Increment(ref clientTimeouts);

            return new ToolOutcome(
                false,
                $"The client did not answer {call.Name} within {core.Limits.ClientToolTimeout.TotalSeconds:0} s.");
        }
        finally
        {
            lock (gate)
            {
                pending.Remove(call.Id);
            }
        }
    }

    private void End(string reason, string? category, Usage used, Usage unreported, Exception? failure, bool refused)
    {
        TurnSummary summary;

        lock (gate)
        {
            // A round whose calls have no results yet (the step limit, a refusal, a cancel mid-round) gets one for
            // each, so the next turn's request is one a provider accepts.
            if (history.LastOrDefault() is AssistantMessage { Calls.Count: > 0 } asked)
            {
                Append(new ToolResultsMessage(
                    [.. asked.Calls.Select(c => new ToolResult(c.Id, false, $"Not run: the turn ended ({reason})."))]));
            }

            // A call the turn ended in the middle of (a cancel, an error) has no outcome yet: it failed, and the client
            // is told so, or it would show the call pending after the turn has ended.
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is ToolItem { Ok: null } unfinished)
                {
                    items[i] = unfinished with { Ok = false };
                    log.Append(new ToolFinishedEvent(unfinished.CallId, false));
                }
            }

            total += used;

            // A refused turn after the first adds nothing to the read, or each would grow it.
            if (!refused || items.LastOrDefault() is not EndItem { Reason: TurnEndReason.Budget })
            {
                items.Add(new EndItem(reason, category));
            }

            log.Append(new TurnEndedEvent(reason, category, used, total));
            turn?.Dispose();
            turn = null;
            LastActive = core.Time.GetUtcNow();
            summary = new TurnSummary(
                core.Provider.Id,
                Id,
                reason,
                used,
                total,
                Caller,
                unreported,
                failure?.GetType().FullName);
        }

        core.TurnEnded?.Invoke(summary);
    }

    // The failure's message may hold what a tool or the provider returned, so it is redacted too; a redactor that is
    // itself what failed gets no second call, or the turn would never reach its end. A host that has not asked for
    // the detail sends the code and title alone (ADR-151's data policy is not a filter for what a failure says).
    private string? Detail(Exception failure)
    {
        if (!core.Limits.ErrorDetail)
        {
            return null;
        }

        try
        {
            return core.Redactor.Redact(failure.Message, Caller);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Emit(AssistantEvent value)
    {
        lock (gate)
        {
            log.Append(value);
        }
    }

    private string Bound(string content)
    {
        int max = core.Limits.MaxToolResultChars;

        if (content.Length <= max)
        {
            return content;
        }

        // A cut inside a surrogate pair would keep half a character in the append-only history, re-sent every round.
        int keep = max > 0 && char.IsHighSurrogate(content[max - 1]) ? max - 1 : max;

        return string.Concat(content.AsSpan(0, keep), $"\n[cut to {max} characters]");
    }

    /// <summary>
    /// The few input values a label shows (design §5.3): top-level strings, numbers and booleans, each short.
    /// </summary>
    private static JsonObject LabelArgs(JsonObject input)
    {
        JsonObject args = [];

        foreach ((string key, JsonNode? value) in input.Take(4))
        {
            if (value is JsonValue scalar)
            {
                string text = scalar.ToString();

                // As in Bound: a cut inside a surrogate pair would store and send half a character in the label.
                int keep = text.Length > 80 && char.IsHighSurrogate(text[79]) ? 79 : 80;
                args[key] = text.Length <= 80 ? scalar.DeepClone() : JsonValue.Create(text[..keep]);
            }
        }

        return args;
    }

    private sealed class Round
    {
        public StringBuilder Text { get; } = new();

        public List<ToolCall> Calls { get; } = [];

        // Text, calls and opaque blocks in the order they came, each run of text as one block.
        public List<ProviderEvent> Blocks { get; } = [];

        public Usage Usage { get; set; } = Usage.None;

        public bool Reported { get; set; }

        public bool Heard { get; set; }

        public TurnRequest? Request { get; set; }

        public ProviderStop? Stop { get; set; }

        public string? Category { get; set; }

        public int? ReplyAt { get; set; }

        public void Add(TextDelta delta)
        {
            if (Blocks.LastOrDefault() is TextDelta run)
            {
                Blocks[^1] = new TextDelta(run.Text + delta.Text);
            }
            else
            {
                Blocks.Add(delta);
            }
        }
    }
}

/// <summary>
/// What a host learns of a turn (design §10): provider, conversation, end reason, usage, whose turn it was, and an
/// estimate for rounds cut short before the provider reported their usage, so a host can count a caller's spend; never
/// text. The estimate is the host's alone: the client's <see cref="TurnEndedEvent"/> carries reported usage.
/// </summary>
public sealed record TurnSummary(
    string Provider,
    string ConversationId,
    string Reason,
    Usage Usage,
    Usage Total,
    Caller Caller,
    Usage Unreported,
    string? Failure = null);

/// <summary>
/// What <see cref="AssistantSession.Start"/> did, so a host answers a running turn and a gone conversation apart.
/// </summary>
public enum TurnStart
{
    Started,
    Running,
    Closed,
}
