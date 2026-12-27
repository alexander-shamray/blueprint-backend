# ADR-313 — A proved number is a contact alone while an SMS provider is named (#2506), amending ADR-052, ADR-086 and ADR-270

**Decision.** While the deployment names an SMS provider,
`KeycloakContactSource` answers a customer whose number is proved, as
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
reads one, with a contact whether or not it also holds a proved mailbox. A
contact is a proved mailbox, a proved number, or both; a customer with
neither, or a disabled one, is still `NoSuchCustomer`, so the user with no
email that
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
counts as not existing is now one with no proved number either. An unproved
mailbox is no mailbox, as
[ADR-086](ADR-086-an-unverified-email-is-no-contact.md)
says, but it no longer hides a proved number beside it. `ContactRecords`
holds such a contact with a null mailbox, and a mail notice for it ends
`Undeliverable` with `NotificationReasons.NoMailbox`, beside the SMS notice
that is sent and the push notice that is dispatched as before. With no
provider named, no number is read, so a customer without a proved mailbox is
`NoSuchCustomer` as before.
**Why.** [ADR-303](ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)
signs a customer up by telephone with no mailbox, and its authenticator writes
the number verified, having proved it with a code. ADR-270 read the number
only beside a proved mailbox, so that customer was `NoSuchCustomer` and
received no notice on any channel, the SMS one included, for an order they
placed. The number is as much the owner's proved fact as the mailbox is: the
profile lets nobody but an administrator and the authenticator write it, so
ADR-086's argument against an address anyone can set does not reach it.
**Consequences.** A customer with a proved number who changes their email and
has not proved it again still receives texts and push notices, where ADR-086
sent them nothing until then; their mail ends `no_mailbox`, not
`no_such_customer`. During a rolling deployment, a version before this one that
reads a row with no mailbox ends that mail notice `not_a_mailbox`, the same
outcome under an older reason. A deployment that drops its SMS provider finds a
number-only customer `NoSuchCustomer` again once their stored contact is read
anew, and their push notices stop with the texts.

**Amended by
[ADR-408](ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)**:
a proved number is a contact only until its proof lapses, after which a
number-only customer is `NoSuchCustomer`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
