# ADR-439 — Remove-service cuts the shared test projects, and CI removes each service and tests what is left (#3032), amending ADR-102

**Decision.** `tools/remove-service` also cuts the test projects that several services share: those under `tests/` whose
directory carries no service's name. A project file loses each item that includes a removed path. A C# file that uses a
namespace of the removed service's projects is deleted, with every file of that project that uses a type only a deleted
file declared. A file that needs the service at run time and names none of its types says so on its first line, as
`// Removed with: <Service>, <Service>`. A shared fixture keeps the part of each service CI removes in a file of its own
behind a partial method, so deleting the file leaves a call that compiles to nothing. The tool also takes the service
out of the lists of holders an erasure request waits for ([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)), which would otherwise wait for an answer nobody
is left to give, and its keys out of the composite form's stress override. CI's `removal-build` job removes one service
at a time, builds the solution, and runs every remaining test that starts no container and the container tests of the
`Platform.*` projects and of Privacy, whose test support holds one of those lists. The services come from
`src/Services`, so one added later is covered with no list to edit. The template, Catalog, is left out because the tool
refuses it. `Inventory`, `Notifications` and `Ordering` are left out for now, held in `PENDING` in
`tools/remove-service/cases.py` until the BFF, Shipping and the composite fixture can be cut from them. [ADR-102](ADR-102-remove-service-lists-what-still-names-a-removed-service-and-edits-no-document.md)
stands on documents: the tool still edits no chapter, ADR or appendix.
**Why.** [ADR-062](ADR-062-the-domain-is-a-reference-implementation.md) tells an adopter to replace the services, and after removing any one of them the solution did not
build. The tool listed the files at fault among hundreds that only mention the name, and nothing in CI built the
solution with one removed, so nobody was told. Marking the lines to cut in each file was rejected: the marks would have
to be kept beside code that changes weekly, where the compiler already knows what a file uses. Conditions in the project
files, true while a service's directory exists, were rejected because an adopter would keep them for ever for services
that are gone.
**Consequences.** The cut is by file, so a file that holds one test of the removed service and one of its neighbour
loses both. The end-to-end journey needs every service but Exchange, so it goes with any one of those, and an adopter
writes one for the services they keep. The tool reads C# with patterns and not a compiler, so what holds it is the build
in CI. That is one job a service, each a whole build. The job leaves the other container suites, those of the other
services that stay, the BFF and the building blocks, to `integration`, which runs them on the tree as it is.

**Amended by [ADR-443](ADR-443-remove-service-keeps-a-proto-a-caller-compiles-3032-amending-adr-439.md)**:
a `.proto` that a remaining project compiles is kept, so the BFF and Shipping are not cut. The cut of the test projects
runs over every one that is left, another service's own included. CI removes Inventory, Notifications and Ordering too,
so `PENDING` is empty, and then every service but the template together. This record is otherwise unchanged.

**Amended by [ADR-446](ADR-446-removing-catalog-leaves-the-scaffold-its-template-3032-amending-adr-439-and-adr-443.md)**:
the tool no longer refuses Catalog, whose removal leaves the scaffold its template. CI removes it alone too, and its
last case removes every service.

**Amended by [ADR-454](ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md)**: the BFF is
cut too, a service at a time, for each service whose part of it stands in files of its own.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
