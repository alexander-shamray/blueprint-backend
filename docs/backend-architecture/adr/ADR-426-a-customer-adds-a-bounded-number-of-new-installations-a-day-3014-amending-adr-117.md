# ADR-426 — A customer adds a bounded number of new installations a day (#3014), amending ADR-117 and ADR-138

**Decision.** Notifications counts the installations each customer registers for the first time and refuses one past
`DeviceTokenOptions.MaxNewInstallations` within `DeviceTokenOptions.NewInstallationWindow`, which starts with the
first of them. This amends [ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md), whose `DeviceTokenOptions.MaxPerSubject` it says bounds a client that
registers in a loop.

Only a registration that would add a row is counted. An app's start, a rotated token and a second customer signing
in on a known installation add none, so none is refused by it. A refused registration writes nothing and takes no
token from the row that holds it. The reply is `LIMITED` with a sequence of 0, and the BFF answers 429 with the
`code` `device.too_many_installations` and no `Retry-After`. The app registers again at its next start.

The count is a row of its own, the customer's id beside when the window began and a number. It names no
installation. The retention pass deletes it once its window has run, and an erasure deletes it on every pass, a
reissued one included, since a number names no act of the subject's to keep. That amends [ADR-138](ADR-138-notifications-erasure-keeps-what-was-written-under-its-request-1192-amending-adr-117-and-adr-120.md), which gives the
erasure's request to every statement but the contact's: this one takes none either.
**Why.** `MaxPerSubject` counts live rows. A row it clears, or a sign-out clears, or a token reappearing elsewhere
clears, holds no customer any more and stays for `DeviceTokenOptions.StaleAfter`, because [ADR-121](ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md) orders later
requests against it. So a client that mints an installation id for every request added rows without limit, and ten
was never the bound.

Deleting the oldest row past the cap instead of clearing it was rejected. It gives up the ordering for that row and
does not close the loop, since a client that signs each installation out never reaches the cap. Counting the cleared
rows was rejected because they would have to keep the customer's id, which the sign-out and the erasure exist to
remove. A count apart from the rows needs neither.
**Consequences.** **The allowance bounds how fast a customer adds rows, not how many there come to be.** Left alone,
their cleared rows are at most the allowance for each day of the stale window. A client that registers its old
installations again keeps those rows as well, because that restarts a row's window and is not counted. That is
accepted: each kept row costs a request in every window. **A customer who sets up more devices than that in one day
gets no push on the last of them** until the app next starts after the window has run, and is told so only by the
app. An installation the retention pass deleted counts as new when it comes back.

Notifications holds one more kind of row about a customer, for a day. An erasure starts the count again, which a
client could use to add more rows, at the cost of a request to erase everything else the platform holds of that
customer. The window is fixed and not sliding, so twice the allowance fits either side of its end.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
