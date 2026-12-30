# ADR-440 — The running version is the one `main` holds for a pull request and the one a release serves for a rollout (#3043), adding to ADR-007 and ADR-026

**Decision.** A version is a commit `main` was pushed to, and that commit is its name. A push tags with it the images
of the services it changed ([ADR-050](ADR-050-the-rollout-reads-the-images-facts-from-its-revision.md)), so a
workload's version is the commit its image was built from. No release tag is made. The version a change must live
beside, which [§7.4](../07-persistence.md) calls the running version and [§15.5](../15-cicd-deployment.md) the previous
release, is one revision for each workload, taken at each of these moments:

| Moment | The running version |
|---|---|
| A pull request | `main` as the change would merge onto it, for every workload |
| The push that lands it | `main` before that push, for every workload |
| A rollout | The revision each installed Helm release serves, the one being rolled and every other it shares a database, a broker or a call with |

1. **One version back must work, in both directions.** The running version works against the schema, the rows, the
   messages, the cached entries and the answers the change makes. The change works against the rows, the messages, the
   cached entries and the answers the running version made, but not against its schema, since the change's own migration
   runs before its code does. The first direction is what a rollback needs too, so a rollback returns to that one
   version and no further.
2. **A pull request is compared whole.** Its commits land in one push, so a step that needs a version before it needs a
   pull request before it.
3. **A longer promise stands.** This record sets a floor. A message that outlives one version keeps the window
   [§9.2](../09-messaging.md) gives it, and a caller at the edge the one [§10.2](../10-api-gateway.md) gives it.
4. **A refusal says what breaks, for which workload, and which versions to roll in which order.**
5. **An exception is a decision of its own.** It needs an ADR that says what the running version cannot do, how the
   release is made without the two side by side, and until when it is not rolled back, and an entry in the check's
   record that names that ADR and the one break it lets through. An entry never names a whole service or a kind of
   break. §15.5's cutover with no overlap is one, and so is a contract changed in place under §9.2 where the service
   that publishes it also consumes it: this record's terms are owed beside that section's.
6. **The repository's owner approves an exception**, before the pull request that carries it merges. The entry links to
   where the owner said so. Neither the change's author nor a reviewer approves one in the owner's place.
7. **An excepted break passes the pull request and the push, and no rollout climbs the ladder across it.** Rolling it
   is an operator's change outside `deploy.yml`, as
   [ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)'s
   is.

**Why.** [ADR-007](ADR-007-migrations-as-a-pre-deploy-job.md) and
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md) state their rules against a
version neither names, and a check cannot compare a change with a version nobody has named. A pull request cannot ask a
cluster what runs, and `main` is the newest version anything can be running. A rollout can ask, and has to: a workload
rolls when somebody dispatches it, so it can go from one revision to another past several releases, each of them safe
beside the one before it. A column added in one release and the old one dropped in a later one passes both pull
requests, and breaks a workload that still serves what came before the first. Only the comparison made at the rollout
sees that, and the one made on the pull request sees a break while it is still cheap to split.

Release tags were rejected: somebody has to cut each one, and a tag would be a second name for the commit the images
already carry. Two versions back was rejected: it adds a release to every multi-release change, and what it buys, a
rollout past a release that was needed, the rollout's own comparison refuses by name. A check at the rollout alone was
rejected because it speaks after the merge, and there is no environment here for it to speak in. Leaving the exception
to a reviewer was rejected because it costs the running system a stop and a rollback, which is not the author's to
spend.

**Consequences.** Part of this is held as it is made: the recorded message shapes ([§12.6](../12-test-strategy.md)),
the Compose model started on the images `main` published
([ADR-331](ADR-331-a-compose-model-starts-on-the-images-already-published-and-a-smoke-leg-holds-it-2720.md)), and the
revision checks the rollout makes for
[ADR-122](ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md),
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)
and ADR-127. Nothing else compares a change with the running version, and a review holds the rest until the check
[#3043](https://github.com/alexander-shamray/blueprint-backend/issues/3043) asks for is built. `main` is newer than what
a deployment runs whenever a release has not been rolled, so a green pull request says that a change is one safe step,
never that it is safe to roll now. A workload left unrolled for long owes, in order, each step its next rollout's
comparison names. Two pull requests judged against one `main` can each be safe and break together, which the push's
comparison finds after the merge, as it does any other such pair ([§15.1](../15-cicd-deployment.md)). A change whose
break is excepted waits for the owner, and an automated session that needs one hands its work back. The releases made by
a stop before this record, as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
was, owe no entry: they are behind `main`, so no pull request meets them. A deployment that still serves a revision from
before one of them meets it at its rollout, and rolls as that release's own record says.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
