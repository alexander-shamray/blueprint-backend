# ADR-273 — A responder outside the platform is an account of its own, on the grant one answer takes (#2518), amending ADR-036

**Decision.** A service that is not in this repository and holds a subject's
personal data answers an erasure request as the platform's own holders do
([§11.7](../11-identity-authorization.md)), under one name in three places: its
entry in `Privacy:Responders`, its broker account `<name>-svc` and its queue
`<name>-privacy`. The account is declared in a definitions file the adopter
keeps and imports beside the platform's, never in `definitions.json`.
`deploy/compose/rabbitmq/outside-responder.json` is that file for one example
responder, with no password, and `check_permissions.py` judges it in CI and
judges an adopter's own when given its path. The grant covers the responder's
own queues, `configure` and `write` on `privacy-completions`, and `configure`
and `read` on the exchanges of `PersonalDataDeleteRequested` and
`PersonalDataDeleteClosed`. As every platform account does, it has `configure`
and `write` on MassTransit's own exchanges whole, and `read` only on the fault
exchanges of what it consumes. It writes no contract and reads no queue of the
platform's. Where
[ADR-036](ADR-036-the-broker-has-a-per-service-identity.md)
says the accounts are declared in `definitions.json`, read: the platform's.
**An absent responder.** Nothing checks that a name in the set belongs to a
service that runs. A request that names an absent one is raised, the other
holders erase and answer, and it goes overdue when its service level runs out.
That raises `ErasureRequestsOverdue`, and `privacy.erasure.overdue.missing`
names the responder. The request never closes by itself
([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)).
It closes when the responder answers, after a reissue if the request was
published before the responder's queue was bound, or when an operator removes
the name from that request
([ADR-136](ADR-136-an-operator-may-amend-an-unclosed-erasure-requests-responder-set-recorded-with-who-when-and-why-1177-amending-adr-092.md)).
**Why.** Privacy already accepted any well-formed name, and no service outside
`src/` had an account to answer on, so naming one made every request overdue.
The gate derives each platform account's grant from its source, and an outside
service has none here, so its grant is stated instead, and it is the same for
every responder. An entry in `definitions.json` would have the platform ship an
adopter's account and would meet each platform release as a conflict. Closing a
request without the absent responder after some time was refused: it is the
silence read as success that ADR-092 exists to prevent.
**Consequences.** Privacy believes the name in an answer
([ADR-094](ADR-094-a-holder-reports-its-erasure-by-sending-to-privacys-queue-and-does-not-publish-it.md)),
and `write` on `privacy-completions` is what lets one be sent, so an outside
responder can answer in any holder's name, as each of the platform's can; an
adopter gives the account only to a service it trusts that far. `configure` on
that name still reaches the queue, and on MassTransit's exchanges the platform's
fault exchanges, so it could delete either. The first is
[ADR-190](ADR-190-holders-send-to-privacys-exchange-and-fault-reads-stop-at-consumed-namespaces-1682-1683-amending-adr-036-and-adr-094.md)'s
residual and the second [§9.4](../09-messaging.md)'s. The gate refuses a grant
that reads any other context's events, so it does not judge a service that also
consumes them; what such an account is owed is not decided here. It reads the
files it is given and no broker, so provisioning a deployed one stays the
obligation ADR-036 makes it. Two adopters' files judged apart can still claim
one prefix, and a platform service added later can take a prefix an adopter
already uses.

**Amended by
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)**:
a grant may read the events of other contexts, each named in full, and publish
the service's own, so the gate no longer refuses either. This record is otherwise
unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
