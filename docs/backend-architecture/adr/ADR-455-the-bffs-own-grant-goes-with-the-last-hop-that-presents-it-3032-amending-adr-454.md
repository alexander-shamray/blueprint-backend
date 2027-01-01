# ADR-455 — The BFF's own grant goes with the last hop that presents it (#3032), amending ADR-454

**Decision.** A part that several services share says so on its first line, or on the line that opens its block:
`// Removed with the last of: Catalog, Inventory`. [`tools/remove-service`](../../../tools/remove-service/README.md)
keeps it until none of them is left. The BFF's own client credentials are the first: `Program.ClientCredentials.cs`
registers them, and Catalog's pricing hop and Inventory's stock hop present them
([§11.5](../11-identity-authorization.md)). With the last of the two go that file, its keys in Compose, the realm's
`web-bff` client, and the grant of both BFF releases: the values, the capability in the canary's descriptors and the
library chart's list of holders. Files that hold no comment, which JSON and that list are, follow the code instead: the
tool takes the grant out of them when no C# left under `src/BFF` attaches `ClientCredentialsHandler`. The realm gate
owes `web-bff` while `Program.ClientCredentials.cs` is in the tree, and refuses the client once it is not.
**Why.** With the hops gone, the Secret was mounted by two releases and the client held a secret and a grant, for a host
that presents neither. ADR-454 gave a file to one service only, so Catalog's hop stayed on the empty platform to keep
the charts' smoke run true. Giving the grant to Catalog alone was rejected, because Inventory's hop still needs it
there. Keeping the grant for the next hop an adopter writes was rejected too: an idle secret is what
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md) sizes a client to
avoid.
**Consequences.** An adopter whose new service the BFF calls under its own grant puts the grant back: the registration,
the three settings, the client and the two releases' values. A third hop under the grant has to add its service's name
to every such line. One that does not is found only by a removal, and not by the compiler: the registration goes, the
hop and the realm's client stay, and the realm gate in `removal-build` refuses a client whose holder is gone. The suite
that proves a realm's token creates its own client, since every shipped one goes with its host.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
