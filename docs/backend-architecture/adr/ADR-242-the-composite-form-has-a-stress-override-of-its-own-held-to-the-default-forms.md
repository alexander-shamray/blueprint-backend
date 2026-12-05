# ADR-242 — The composite form has a stress override of its own, held to the default form's

**Decision.** `deploy/compose/docker-compose.composite.stress.yml` is the
stress override of
[ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)'s
composite form, added after `docker-compose.composite.yml` for
`deploy/observability/README.md`'s stress run and never alone. It decides no
value. `docker-compose.stress.yml` stays the owner of everything
[ADR-157](ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md),
[ADR-160](ADR-160-the-stress-override-samples-traces-parent-based-1533.md),
[ADR-162](ADR-162-the-stress-override-bounds-the-observer-and-the-collector-sheds-within-its-bound-1534.md)
and
[ADR-170](ADR-170-the-stress-runs-generator-runs-on-the-compose-network-1582.md)
put there, and the new file says it again in the one shape the form reads: a
host's keys under that host's `Hosts__{name}__` prefix on the `composite`
service, the sampling anchor merged once into that service, and the
observer's two services and the generator extended from the owner's, with
the generator's base address moved to the gateway's port in the one
container. `StressOverrideTests` in `tests/Platform.Composite.Tests` holds
the two files alike: every key and value the owner gives a host is here
under its prefix and no other is, the anchors are equal, and every service
of the owner's that is no host is extended.
[ADR-158](ADR-158-the-stress-override-runs-orderingapi-at-its-charts-replica-floor-1525.md)'s
replica floor is not carried, because the form runs one of each host.
**Why.** The owner's override names the default form's services, which the
composite model does not have, so Compose refuses the two together and the
stress run could not be made on the form at all; a comparison of the two
forms under load had to be driven by a tool of its own, which measured
neither form as the run does. A prefix cannot be merged from another file
and an anchor does not cross one, so the keys are written twice whatever is
done, and the choice left is whether anything holds them alike. Extending
was taken wherever Compose allows it, which is every service whose name the
two models share. Generating the file from the owner's was declined: a
generated Compose file is one more thing to run before `up`, where a suite
that fails says the same with nothing to run.
**Consequences.** A value raised for a stress run is raised in two files, and
the second is found by a failing test, not by the edit. A figure from the
composite form is read against one Ordering and one outbox dispatcher where
the default form's is read against the chart's floor, so the two runs differ
by more than the form, and a summary does not say so.
[ADR-230](ADR-230-in-the-composite-host-one-provider-owns-every-span-and-each-meter-no-hosts-factory-made-adding-to-adr-226.md)'s
loss shows in the summary too: the broker's and the runtime's series are the
process's, so what it names by service from those is under one name.
[ADR-172](ADR-172-the-stress-runs-generator-may-run-on-a-second-machine-1589-adding-to-adr-170.md)'s
second machine is not offered for this form; nothing here publishes the
gateway beyond loopback.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
