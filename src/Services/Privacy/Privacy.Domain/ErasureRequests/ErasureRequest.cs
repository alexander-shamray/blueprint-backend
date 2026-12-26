using Common.Domain;
using Privacy.Domain.ErasureRequests.Events;

namespace Privacy.Domain.ErasureRequests;

/// <summary>One data subject's request to be erased, and what the holders have answered (ADR-092).</summary>
/// <remarks>
/// The set is stored as raised, so a configuration change moves no open request; only an operator's recorded
/// amendment does (ADR-136). The subject's id stays until the request closes and the hash replaces it (ADR-092).
/// </remarks>
public sealed class ErasureRequest : AggregateRoot<Guid>
{
    /// <summary>The widest a responder's name may be.</summary>
    public const int MaxResponderLength = 32;

    /// <summary>The width of the column the whole set is joined into, which the set may not outgrow.</summary>
    public const int MaxRespondersLength = 400;

    /// <summary>The most names that width holds: one character each, and a comma between them.</summary>
    public const int MaxResponders = (MaxRespondersLength + 1) / 2;

    /// <summary>The longest reason an amendment may give.</summary>
    public const int MaxReasonLength = 400;

    /// <summary>The longest limit on retention a request takes: past a century it is a typing mistake, and the date it
    /// gives soon has no <see cref="DateTimeOffset"/>.</summary>
    public static readonly TimeSpan MaxRetentionLimit = TimeSpan.FromDays(36_525);

    private string _respondersCsv = "";
    private readonly List<ErasureCompletion> _completions = [];
    private readonly List<ErasureAmendment> _amendments = [];

    /// <summary>The subject, or null once the request has closed and only the hash remains.</summary>
    public Guid? SubjectId { get; private set; }

    /// <summary>Whose data this asks for; a subject has at most one unclosed request of each kind (ADR-276).</summary>
    public SubjectKind SubjectKind { get; private set; }

    public ErasureStatus Status { get; private set; }

    public DateTimeOffset RaisedAt { get; private set; }

    /// <summary>When the request becomes overdue if it is still open (ADR-092).</summary>
    public DateTimeOffset DueAt { get; private set; }

    /// <summary>The latest a holder may keep a record past this request, which only a reissue makes later, or null when
    /// it may keep none (ADR-276).</summary>
    public DateTimeOffset? MayRetainUntil { get; private set; }

    /// <summary>The holders expected to answer: the set it was raised with, as any amendment left it.</summary>
    public IReadOnlyList<string> Responders => _respondersCsv.Split(',');

    /// <summary>Every answer heard, including any the request does not count.</summary>
    public IReadOnlyList<ErasureCompletion> Completions => _completions.AsReadOnly();

    /// <summary>Each change an operator made to the set, in order.</summary>
    public IReadOnlyList<ErasureAmendment> Amendments => _amendments.AsReadOnly();

    /// <summary>The hash the holders' audit rows carry, which replaces the subject's id when the request
    /// closes.</summary>
    public string? SubjectHash { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public DateTimeOffset? OverdueAt { get; private set; }

    /// <summary>How many times an operator has reissued the request (ADR-092).</summary>
    public int Reissues { get; private set; }

    /// <summary>The expected holders that have not yet been counted.</summary>
    public IReadOnlyList<string> Missing
    {
        get
        {
            List<string> missing = [];
            foreach (string responder in Responders)
            {
                if (!IsCounted(responder))
                    missing.Add(responder);
            }

            return missing;
        }
    }

    // EF Core materialisation only (§5.4).
    private ErasureRequest() { }

    public static ErasureRequest Raise(
        Guid requestId,
        Guid subjectId,
        IReadOnlyCollection<string> responders,
        TimeSpan completionSlo,
        DateTimeOffset now,
        SubjectKind kind = SubjectKind.Customer,
        TimeSpan retentionLimit = default)
    {
        if (requestId == Guid.Empty)
            throw new DomainException("An erasure request needs an id.");

        if (subjectId == Guid.Empty)
            throw new DomainException("An erasure request needs a subject.");

        if (completionSlo <= TimeSpan.Zero)
            throw new DomainException("An erasure request needs a positive time to complete in.");

        string? unfit = WhyNotAResponderSet(responders);
        if (unfit is not null)
            throw new DomainException(unfit);

        DateTimeOffset? mayRetainUntil = LatestRetention(kind, now, retentionLimit);
        ErasureRequest request = new()
        {
            Id = requestId,
            SubjectId = subjectId,
            SubjectKind = kind,
            MayRetainUntil = mayRetainUntil,
            Status = ErasureStatus.Open,
            RaisedAt = now,
            DueAt = now + completionSlo,
            _respondersCsv = string.Join(',', responders)
        };
        request.Ask(subjectId, now);
        return request;
    }

    /// <summary>
    /// Records a holder's answer, closing the request when every expected holder has been counted.
    /// </summary>
    /// <remarks>A closed request ignores a late answer, since the subject is no longer here to match it to
    /// (ADR-092).</remarks>
    public CompletionOutcome RecordCompletion(
        string responder,
        int count,
        DateTimeOffset now,
        DateTimeOffset? retainedUntil = null)
    {
        if (!IsResponderName(responder))
            throw new DomainException("A completion names a holder by a valid name.");

        if (count < 0)
            throw new DomainException("A holder cannot have erased a negative number of records.");

        if (Status == ErasureStatus.Closed)
            return CompletionOutcome.Ignored;

        bool expected = IsExpected(responder);
        bool counted = expected && Admits(retainedUntil);
        bool countedBefore = IsCounted(responder);

        ErasureCompletion? heard = _completions.Find(c => c.Responder == responder);
        if (heard is null)
            _completions.Add(new ErasureCompletion(responder, count, counted, now, retainedUntil));
        else
            heard.Repeat(count, counted, now, retainedUntil);

        if (!expected)
            return CompletionOutcome.Unexpected;

        if (!counted)
            return CompletionOutcome.RetainedTooLong;

        if (countedBefore)
            return CompletionOutcome.Repeated;

        if (Missing.Count == 0)
            Close(now);

        return CompletionOutcome.Counted;
    }

    /// <summary>Moves an open request that has outlived its due time to overdue; false when it has not.</summary>
    public bool MarkOverdue(DateTimeOffset now)
    {
        if (Status != ErasureStatus.Open || now < DueAt)
            return false;

        Status = ErasureStatus.Overdue;
        OverdueAt = now;
        return true;
    }

    /// <summary>Asks the holders again under the same request, with a fresh time to answer in; false for a closed one,
    /// which no longer holds the subject to ask about (ADR-092).</summary>
    /// <remarks>A longer limit lets a holder that kept a record too long be counted when it answers again. A shorter
    /// one moves nothing, since a holder may have been counted under the longer (ADR-276).</remarks>
    public bool Reissue(TimeSpan completionSlo, DateTimeOffset now, TimeSpan retentionLimit = default)
    {
        if (completionSlo <= TimeSpan.Zero)
            throw new DomainException("A reissue needs a positive time to complete in.");

        if (Status == ErasureStatus.Closed || SubjectId is not { } subject)
            return false;

        DateTimeOffset? latest = LatestRetention(SubjectKind, RaisedAt, retentionLimit);
        if (MayRetainUntil is null || latest > MayRetainUntil)
            MayRetainUntil = latest;

        Status = ErasureStatus.Open;
        DueAt = now + completionSlo;
        OverdueAt = null;
        Reissues++;
        Ask(subject, now);
        return true;
    }

    /// <summary>
    /// Changes the set of a request that has not closed, records who did it and why, and closes the request when
    /// every holder left in the set has been counted; true when it closed. Publishes at most that close (ADR-139):
    /// a holder the change adds is asked by a reissue (ADR-136).
    /// </summary>
    public bool AmendResponders(
        IReadOnlyCollection<string> add,
        IReadOnlyCollection<string> remove,
        string reason,
        Guid amendedBy,
        DateTimeOffset now)
    {
        string? unfit = WhyNotAnAmendment(add, remove);
        if (unfit is not null)
            throw new DomainException(unfit);

        // The validator's rule as well, since the reason is the audit trail's whoever calls (ADR-216).
        if (!VisibleText.Holds(reason, MaxReasonLength))
        {
            throw new DomainException(
                $"An amendment gives a reason of at most {MaxReasonLength} characters, with no control, format or " +
                "separator character.");
        }

        if (amendedBy == Guid.Empty)
            throw new DomainException("An amendment names the operator who made it.");

        _respondersCsv = string.Join(',', AmendedSet(add, remove));

        foreach (ErasureCompletion heard in _completions)
            heard.Recount(IsExpected(heard.Responder) && Admits(heard.RetainedUntil));

        _amendments.Add(new ErasureAmendment(_amendments.Count + 1, add, remove, reason, amendedBy, now));

        if (Missing.Count > 0)
            return false;

        Close(now);
        return true;
    }

    /// <summary>Why the set cannot take this change, or null when it can.</summary>
    public string? WhyNotAnAmendment(IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove)
    {
        if (Status == ErasureStatus.Closed)
            return "The request has closed, so its set no longer decides anything.";

        if (add.Count == 0 && remove.Count == 0)
            return "An amendment adds or removes at least one holder.";

        List<string> named = new(add);
        named.AddRange(remove);

        foreach (string name in named)
        {
            if (!IsResponderName(name))
            {
                return $"'{name}' is not a lower-case name of letters, digits and hyphens, " +
                    $"at most {MaxResponderLength} long, not starting with a hyphen.";
            }
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string name in named)
        {
            if (!seen.Add(name))
                return $"'{name}' is named twice.";
        }

        foreach (string name in add)
        {
            if (IsExpected(name))
                return $"'{name}' is already in the set.";
        }

        foreach (string name in remove)
        {
            if (!IsExpected(name))
                return $"'{name}' is not in the set.";
        }

        return WhyNotAResponderSet(AmendedSet(add, remove));
    }

    /// <summary>
    /// Why a set cannot be a request's, or null when it can. The aggregate and the options both ask, so the host
    /// refuses at start what the first request would refuse.
    /// </summary>
    public static string? WhyNotAResponderSet(IReadOnlyCollection<string> responders)
    {
        if (responders.Count == 0)
            return "An erasure request needs at least one holder to answer it.";

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string responder in responders)
        {
            if (!IsResponderName(responder))
            {
                return $"'{responder}' is not a lower-case name of letters, digits and hyphens, " +
                    $"at most {MaxResponderLength} long, not starting with a hyphen.";
            }

            if (!seen.Add(responder))
                return $"'{responder}' is named twice.";
        }

        return string.Join(',', responders).Length > MaxRespondersLength
            ? $"The holders together are over {MaxRespondersLength} characters, the width the set is stored in."
            : null;
    }

    /// <summary>Whether a holder may be given this long to keep a record; zero is none at all.</summary>
    public static bool IsRetentionLimit(TimeSpan limit) => limit >= TimeSpan.Zero && limit <= MaxRetentionLimit;

    // An event for each kind, since a holder of the other kind's data must not hear the request at all (ADR-276).
    private void Ask(Guid subjectId, DateTimeOffset now) =>
        Raise(SubjectKind switch
        {
            SubjectKind.Customer => new ErasureRequestedDomainEvent(Id, subjectId, now),
            SubjectKind.Worker => new WorkerErasureRequestedDomainEvent(Id, subjectId, now),
            _ => throw new DomainException($"No holder is asked about a subject of kind {SubjectKind}.")
        });

    private static DateTimeOffset? LatestRetention(SubjectKind kind, DateTimeOffset raisedAt, TimeSpan limit)
    {
        if (!IsRetentionLimit(limit))
            throw new DomainException("A limit on retention is not negative, and no longer than a century.");

        if (limit == TimeSpan.Zero)
            return null;

        // A customer's holders anonymise what the law has them keep, so none has a record to keep (ADR-276).
        if (kind == SubjectKind.Customer)
            throw new DomainException("A request about a customer lets no holder keep a record past it.");

        return raisedAt + limit;
    }

    private bool Admits(DateTimeOffset? retainedUntil) => retainedUntil is null || retainedUntil <= MayRetainUntil;

    // The set in its current order, less what goes, then what arrives in the order given.
    private List<string> AmendedSet(IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove)
    {
        HashSet<string> going = new(remove, StringComparer.Ordinal);
        List<string> set = [];

        foreach (string responder in Responders)
        {
            if (!going.Contains(responder))
                set.Add(responder);
        }

        set.AddRange(add);
        return set;
    }

    private bool IsExpected(string responder)
    {
        foreach (string expected in Responders)
        {
            if (expected == responder)
                return true;
        }

        return false;
    }

    private bool IsCounted(string responder)
    {
        foreach (ErasureCompletion heard in _completions)
        {
            if (heard.Counted && heard.Responder == responder)
                return true;
        }

        return false;
    }

    // The id goes and its hash stays, so what the closed row proves is that the holders answered, not for whom.
    private void Close(DateTimeOffset now)
    {
        SubjectHash = PersonalDataErasure.HashSubject(Id, SubjectId!.Value);
        SubjectId = null;
        Status = ErasureStatus.Closed;
        ClosedAt = now;

        // A close that dropped a holder not heard from by now says nothing of that holder's data, so the holders are
        // not told, and keep asking the request's rows (ADR-139).
        if (EveryRemovedHolderAnswered())
            Raise(new ErasureRequestClosedDomainEvent(Id, now));
    }

    private bool EveryRemovedHolderAnswered()
    {
        foreach (ErasureAmendment amendment in _amendments)
        {
            foreach (string removed in amendment.Removed.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!WasHeard(removed))
                    return false;
            }
        }

        return true;
    }

    private bool WasHeard(string responder)
    {
        foreach (ErasureCompletion heard in _completions)
        {
            if (heard.Responder == responder)
                return true;
        }

        return false;
    }

    /// <summary>A name never holds a comma, which is what lets the set be stored as one delimited column.</summary>
    public static bool IsResponderName(string name)
    {
        if (name.Length is 0 or > MaxResponderLength || name[0] == '-')
            return false;

        foreach (char c in name)
        {
            if (c is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '-')
                return false;
        }

        return true;
    }
}
