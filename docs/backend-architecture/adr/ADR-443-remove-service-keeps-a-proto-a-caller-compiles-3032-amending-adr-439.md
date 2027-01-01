# ADR-443 — Remove-service keeps a .proto that a remaining project compiles (#3032), amending ADR-439

**Decision.** When `tools/remove-service` removes a service whose `.proto` a remaining project compiles, it
moves that file to `src/BuildingBlocks/Common.Contracts/Protos/<Service>/`, and points each project file that
links it and each Dockerfile that copies it there. A file moved this way is deleted with the last project that
links it. The caller itself stays, as [ADR-102](ADR-102-remove-service-lists-what-still-names-a-removed-service-and-edits-no-document.md) has it: the tool lists it, and the adopter decides. The cut of
the test projects in [ADR-439](ADR-439-remove-service-cuts-the-shared-test-projects-and-ci-removes-each-service-3032-amending-adr-102.md), its `// Removed with:` line included, now runs over every test project that is
left, another service's own among them. CI's `removal-build` now removes `Inventory` and `Notifications` too.
`Ordering` is the one name left in `PENDING`, and once it is gone the job also removes every service but the
template together.
**Why.** The BFF and Shipping compile their peers' contracts out of the owner's directory ([§15.1](../15-cicd-deployment.md)), so
removing the owner broke their build. ADR-439 expected those callers to be cut. That would delete the BFF's
device and preference endpoints, its assistant's stock read and Shipping's read of an address, which an adopter
who puts another service in the owner's place still needs, and the contract is what the new service has to
serve. The events of a removed service already stay in `Common.Contracts` for that reason, and a `.proto` is a
contract too. It sits in that project's directory only: the callers link it as source and `Common.Contracts`
compiles nothing from it, so what the assembly holds is still what [§4.3](../04-solution-structure.md) allows.
**Consequences.** What is left builds and starts, and its calls to the removed host fail until somebody points
them at another or deletes them; the tool's list of mentions is what says where they are. In a fork a `.proto`
may then sit beside the contracts and not with the service that serves it, until that service takes it back.
`Ordering` waits because Privacy's own suites and the shared test of the domain projects still name it.

**Carried out in #3032**: none of those suites needs `Ordering` to be there any longer. The erasure tests answer as the
holders that are left, the one suite that publishes Ordering's own event is removed with it, and the test of the domain
projects reads the services from the tree. `PENDING` is empty, and `removal-build` removes Ordering, and every service
but the template together.

**Amended by [ADR-446](ADR-446-removing-catalog-leaves-the-scaffold-its-template-3032-amending-adr-439-and-adr-443.md)**: the
tool removes the template too, so CI removes it alone as well, and the last case removes every service.

**Amended by [ADR-454](ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md)**: the BFF's part of a
service goes with the service, its link to the `.proto` included, so the file is kept for a caller with no such part.

**Amended by [ADR-459](ADR-459-a-removed-services-contracts-go-with-the-last-code-that-names-them-3032-amending-adr-443.md)**: the
events of a removed service stay only while code that is left names them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
