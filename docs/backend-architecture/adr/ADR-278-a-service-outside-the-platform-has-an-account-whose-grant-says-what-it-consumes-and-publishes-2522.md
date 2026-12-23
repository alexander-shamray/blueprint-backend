# ADR-278 — A service outside the platform has a broker account whose grant says what it consumes and publishes (#2522), amending ADR-036, ADR-273 and ADR-276

**Decision.** A service that is not in this repository and is built on the
published blocks
([ADR-263](ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md))
has a broker account of its own, declared in a definitions file its adopter
keeps and imports beside the platform's, as
[ADR-273](ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)
decided for an erasure responder. One name gives the account, `<name>-svc`, the
prefix of its queues, `<name>-`, and the namespace its own messages are declared
under, the name in Pascal case, so their exchanges are its own. The grant has up
to three parts beside its queues and MassTransit's own exchanges: each platform
event it consumes, named one by one with the fault exchange of each; its own
namespace, with `write` on the interface exchange a publish binds to; and
ADR-273's answer to an erasure request, for a customer's holder, a worker's
([ADR-276](ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md))
or both, by the request it hears. It writes no platform event, and no command
queue but `privacy-completions`, where that answer goes. `check_permissions.py`
reads the parts off the grant itself and holds each to what it takes, in CI for
`deploy/compose/rabbitmq/outside-service.json` and for an adopter's own file
given on its command line. Its exchanges and bindings are declared by the
service itself as it runs, as every platform service's are, so no chart and no
definitions file holds one. Where
[ADR-036](ADR-036-the-broker-has-a-per-service-identity.md) says the accounts
are declared in `definitions.json`, read: the platform's.
**Why.** The blocks were published so that such a service could use the same
outbox and consumers, and the broker refused it: `definitions.json` is the
platform's, and an edit to it meets each release as a conflict. The gate derives
a platform account's grant from the service's source, which here is in another
repository. The grant already says which events it is for, so it is read as the
declaration, and a manifest beside it would be a second copy to keep in step. A
namespace derived from the name is what lets the gate tell one adopter's
messages from another's and from the platform's, with no source to read. An
event is named in full because `read` on a namespace receives every event the
context adds later, which nobody agreed to send outside the platform.
[ADR-191](ADR-191-a-consumer-takes-a-delivery-only-through-its-types-exchange-or-its-endpoints-own-1684-amending-adr-036.md)
is unchanged and now has an outside publisher to hold against: the account can
write its own exchange and name a platform event in the envelope, and
`SourceExchangeFilter` refuses it on an endpoint that binds both.
**Consequences.** The gate cannot see an event the service consumes and its
grant leaves out, which a platform service's derivation catches: the broker
refuses the bind and the service's bus never becomes ready. An adopter whose
namespaces start with a company's name does not fit the rule and declares its
messages under the service's name. One outside service cannot be granted
another's events: the gate knows no type of either, and what such a grant is
owed is not decided here. `configure` on a consumed event's exchange lets the
account delete it, and on MassTransit's it reaches the platform's fault
exchanges, ADR-036's residual for every account. A platform event that is
renamed or retired makes an adopter's file fail the check, which is when the
adopter hears of it. The filter protects only the endpoints that call it, and
nothing here reads an outside service's code to see that it does. Provisioning a
deployed broker stays the obligation ADR-036 makes it.

**Amended by
[ADR-288](ADR-288-a-service-outside-the-platform-has-a-redis-user-of-its-own-limited-to-its-key-prefix-2571-amending-adr-278.md)**:
a service that calls `AddRedisConnections` has a Redis user of its own beside
its broker account, on the same name, and never instances of its own. This
record is otherwise unchanged.

**Amended by
[ADR-338](ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)**:
an account may also be granted `ordering-picking-commands`, the queue that takes
a picking service's two commands.

**Amended by
[ADR-376](ADR-376-an-outside-account-may-read-another-outside-services-events-2890.md)**:
an account may also consume another outside service's events, named in full,
and publishes only when it writes its own namespace or the interface exchange.

**Amended by
[ADR-378](ADR-378-an-outside-accounts-grant-is-spelled-in-names-and-compared-branch-by-branch-2907-amending-adr-278.md)**:
every verb of an account's grant is spelled in names, and each branch of it is
compared with what the account is owed.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
