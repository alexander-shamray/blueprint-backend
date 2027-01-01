# ADR-459 — A removed service's contracts go with the last code that names them (#3032), amending ADR-443

**Decision.** A removed service's `Common.Contracts/<Service>/` stays while any C# left under `src`, `tests` or `tools`
names a type of it, or while a contract that stays is made of one. The removal that takes the last such code deletes the
directory, with the service's samples and recorded shapes under `tests/Platform.IntegrationTests/Contracts/<Service>/`,
whether the service it removes is the contracts' own or a consumer of them. A name in a comment or a string keeps
nothing. On the empty platform `Common.Contracts` holds `IIntegrationEvent` and no context, and the floors of the
contract suites and of the broker permission gate, which refuse to read no contract, ask only where one is. The release
gate's suite compares what it reads with what the tree holds, and takes a kept contract or `.proto` for what it is. The
broker gate refuses a service's grant on a context nobody declares, but for its own, which a new service is granted
before it has a contract, since no probe is made of one that is gone. `docs/personal-data.md` loses the service's part
the same way: each row it owns, each row of a third party its chart names, and what a `Removed with` marker says is its
own.
**Why.** [ADR-443](ADR-443-remove-service-keeps-a-proto-a-caller-compiles-3032-amending-adr-439.md) kept every event of a
removed service, because its consumers compile against them. That holds while there is a consumer. With none left, an
event is a shape the adopter's first service has to be told apart from, and a record the contract gate holds it to.
Deleting the contracts with their own service was rejected, since it breaks the build of each peer that hears them, and
so was asking only once every service is gone, since an adopter who keeps one sample would keep the contracts of all.
The use is read from the code and not from markers, because a contract has as many consumers as services choose to be,
and a marker on it would have to name them all.
**Consequences.** What a removal deletes depends on what was removed before it, and ends the same in any order. Code an
adopter wrote that names a sample event keeps that service's contracts until it stops. A consumer outside this
repository is not seen, so an adopter who has one restores the directory it reads. `removal-build` plants the record of
a contract that is gone and a window the map names and no type holds, and the two suites have to refuse them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
