# ADR-296 — A text the first SMS provider reports failed is handed to a second under the same id (#2505), amending ADR-052, ADR-175, ADR-270 and ADR-294

**Decision.** Notifications' worker may name a second SMS provider beside
the first, `Sms__Fallback__BaseUrl` and `Sms__Fallback__ApiKey`, both or
neither, on
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)'s
terms for the first's pair. The host refuses to start with a second and no
first, or with the first's address named again. A text whose status the
first reads `failed`
([ADR-294](ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md))
is not ended while the customer's pair for it still stands: the reads ask
the pair again, as a send does
([ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)),
and only while its newest entry is still the one the intent was decided
under, so the row's one `ConsentEntryId` names both sends, mark the row
`FellBack` and make it `Pending` again, and the next send pass hands the
second the stamped text under the same id. A pair withdrawn or written
again since the intent, or a row an erasure has anonymised, ends the
text `Undeliverable` with `NotificationReasons.NotDelivered`, as with no
second. From then on every send and status read of the row goes to the
second, whose answer ends it as one provider's would, and a row falls back
once. **A refusal is never handed on**: a `422` says the number will never
be sent to, one whose holder opted out among them, so it ends the text as
before. **Nor is a fault**: no answer, a `408`, a `429`, a `5xx`, a refused
key or an open breaker makes the text wait for its own provider. Each
provider has its own client on `SmsHop`'s figures and its own breaker, which
parks only the texts that provider holds, by a lane read from `Channel` and
`FellBack`, both included in the send and status-read claims' indexes so a
parked row is passed over inside them
([ADR-175](ADR-175-the-send-claims-index-is-keyed-on-the-notices-id-1607.md)), and
`notifications.sms.unavailable` carries a `provider` attribute, `primary` or
`fallback`.
**Why.** ADR-270 kept the fallback back because a notice handed to a second
provider after an unknown answer from the first is a duplicate the id
cannot prevent across two providers. A failed status is not unknown:
[`sms-provider-v1.yaml`](../../protocols/sms-provider-v1.yaml) says a
provider sends at most one message under an id and answers a repeat as it
answered the first, so a text the first reported failed is sent by it never
again, and the second sends it at most once. A fault is the unknown answer
itself: a send that timed out may have been taken, and the status read
cannot tell, since a `404` means no status held or none yet. So the outage,
which a second provider is most often bought for, stays the first's to wait
out rather than a second text a customer is charged for and woken by. A
refusal is the number's word rather than the route's, and a second route
around a holder's opt-out is the one thing the fallback must never be. The
pair is asked again because a second processor is a new send, which a
withdrawal reaches under ADR-120, where a resend to the first is not; the
hand-on is the second's intent, and a resend to it after a lost answer is
decided under that, as ADR-120 decides the first's, since asking again then
could record as withdrawn a text the second has sent.
**Consequences.** **A handed-on text is waiting again**, so
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
give-up age, still counted from the row's creation, reaches it: a text the
first reports failed late may reach the send pass past it and end
`gave_up` without the second being asked, which ADR-294 said an accepted
text never does. **An outage of the first still makes its texts wait.**
**A pair written again between the intent and the failure ends the text**,
an opt-in renewed included: the row names one entry, and a second column to
name the hand-on's own was judged not worth the schema, so the evidence of
the first send is kept and the second is not made.
**The chart does not name a second provider yet.** A worker from before
this record reads neither key and sends a handed-on row to the first again,
which answers as it did, so it sends nothing twice; but it misreads the row,
ending it on the first's word while the second may still deliver it, so
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)'s
hold has to keep `sms.fallback.baseUrl` empty until both tracks run this
record, and the hold names a commit already on `main`, so the chart's values
follow this one. Until then the two keys are an exception to
[§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart when its
host's code reads it, as ADR-270's were. **The second is one more processor
shown personal data**, the number and the text of each notice handed to it,
and is owed as a chart value under
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)'s
rule 3 before any deployment it renders shows it anything. **A second
provider taken out of a deployment** leaves the rows handed to it waiting,
backed off, until it is named again or the give-up age or the reads' horizon
ends them; none goes back to the first. The column defaults false, so a
version from before it writes rows the first provider holds.

**Amended by
[ADR-297](ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)**,
which ends the exception this record's consequences state: the chart names the
second provider by `sms.fallback.baseUrl` and `sms.fallback.apiKeySecretRef`,
held empty under ADR-126 until the last commit of the pull request that
added this record.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
