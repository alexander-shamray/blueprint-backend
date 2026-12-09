# ADR-276 — An erasure request names a subject kind, each kind has its own holders, and a worker's may keep records past it (#2512), amending ADR-092

**Decision.** An `ErasureRequest` is about one `SubjectKind`, a customer or a
worker the adopter employs, and the caller who raises it names which; left out,
it is a customer. `Privacy:Responders` stays the customer's set and
`Privacy:WorkerResponders` is the worker's, each read once and stored on the
request as
[ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)
has it. A subject has at most one unclosed request of each kind, and a raise for
that subject and kind returns it, so somebody who is both a customer and a
worker is asked about twice and neither request touches what the other asks for.
A worker's request is published as `WorkerPersonalDataDeleteRequested`, an event
of its own; the completion and the close are the customer's.
`Privacy:WorkerResponders` may be empty, as it is in the reference domain, and a
request about a worker is then refused with
`erasure_request.no_holder_for_kind`.
**A record the law has a worker's holder keep outlasts the request.** The holder
erases the rest and answers with `RetainedUntil`, when the last record it keeps
goes. Until then it uses that record for the duty that has it kept and for
nothing else, and gives it to no other holder. `Privacy:WorkerRetentionLimit`,
the adopter's reading of the law
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)),
is the longest a holder may keep one after the request was raised, and zero
means none. The latest date is stored on the request as `MayRetainUntil`. An
answer within it counts and the request closes, with the date kept on the
answer. An answer past it is recorded and not counted, so its holder stays
missing and the request goes overdue in its name. A request about a customer
admits no date, since a customer's holder anonymises what it must keep.
**Why.** The request is a broadcast, and every holder that hears one erases. A
kind carried as a member of `PersonalDataDeleteRequested` would be ignored by a
holder that does not know it, and that holder would erase the customer's data of
a person who asked about their employment; [§9.2](../09-messaging.md) calls such
a change of meaning a breaking one. A type of its own reaches only a queue bound
to it. Kinds named in configuration were refused for the same reason: the type a
holder binds is code. Employment records are kept for years by law, and the two
other ways to fit that were refused. A request held open until the last record
goes would keep the worker's id in Privacy for those years and stay overdue for
all of them. A holder that answered as though it had erased everything would
make the request evidence of something untrue. A limit and not a plain yes: a
holder that keeps its records for ever could otherwise say so and be counted.
**Consequences.** The date is a promise that Privacy records and does not
follow: it has let the subject go, so the holder's own purge is what keeps it,
as it keeps every other window in
[`docs/personal-data.md`](../../personal-data.md). The limit counts from the
request, so a request about a worker is raised once the employment has ended;
before that no holder knows the date. A reissue reads the limit again and moves
`MayRetainUntil` when that makes it later, still counted from the raise: without
it a limit set too short would leave the request overdue with a truthful holder
missing, and
[ADR-136](ADR-136-an-operator-may-amend-an-unclosed-erasure-requests-responder-set-recorded-with-who-when-and-why-1177-amending-adr-092.md)'s
amendment is no way out, since it cannot remove the last holder and a removal
says the holder has nothing. A shorter limit moves no open request. No service
in this repository consumes the new event, which
[§3.2](../03-bounded-contexts.md) otherwise refuses, so the messaging gate's
`outside.txt` names it. **A worker's holders are named only once no replica of a
release before this one runs or will be rolled back to**: such a replica takes a
worker's open request for a customer's, returns it to a raise about the customer
and, on a reissue, asks the customer's holders to erase. So no chart carries the
two settings until
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)'s
hold can name a commit on `main` that reads them. Until
`check_permissions.py` knows the new event, it judges an outside responder's
account by the customer's
([ADR-273](ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md))
and refuses one that reads the worker's.

**Amended by
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)**:
`check_permissions.py` knows the worker's request, and judges an outside holder
by the kind of subject whose request its grant reads. This record is otherwise
unchanged.

**Amended by
[ADR-287](ADR-287-a-workers-holders-and-retention-limit-are-privacy-chart-values-held-empty-by-adr-126-2512.md)**:
Privacy's chart carries both settings, the holders held empty by ADR-126's
hold until the commit that reads them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
