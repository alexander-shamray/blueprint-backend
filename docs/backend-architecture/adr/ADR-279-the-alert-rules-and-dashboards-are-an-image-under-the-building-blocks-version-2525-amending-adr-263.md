# ADR-279 — The alert rules and dashboards are published as an image under the building blocks' version (#2525), amending ADR-263

**Decision.** `deploy/observability/Dockerfile` builds `observability-rules`:
the loaded rule file under `/alerts` and every dashboard under `/dashboards`, on
`scratch`, with nothing that runs. It is one more leg of `ci.yml`'s image
matrix, so it is built with an SBOM on a pull request and pushed, signed,
attested and tagged `main` on `main` as
[ADR-109](ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)
and
[ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)
have every image.
**Its version is the building blocks'.** The push that publishes it also tags it
with the version
[ADR-263](ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md)'s
set takes in that run, and the image carries it as
`org.opencontainers.image.version`, so a digest or `main` names it too. Rules at
a version expect `Blueprint.Common.*` at that version and at no other. To keep
that true a push selects both or neither: one filter, `building-blocks`, decides
for the rules and for the set, so a change to the rule file, to a dashboard, to
their Dockerfile or to `.dockerignore` now publishes the set as well. `ci.yml`'s
`changes` job names the version, and the `packages` job fails unless each block
packed under it. A version tag that exists is never moved. A dispatch publishes
no set, so it builds no rules, where ADR-109 has it build every image.
**What is left out.** `awaiting-signal.yaml`, whose rules cannot fire
([§13.6](../13-observability.md)), and the runbooks: `runbook_url` stays a path
in this repository, read at the commit `org.opencontainers.image.revision`
names. `deploy/observability/check.py` holds the Dockerfile to the files it
judged.
**Why.** The rules select by `service_name` and by queue suffix, so they cover a
service built elsewhere ([§13.10](../13-observability.md)), and an adopter could
load them only by copying, which is a second owner of each threshold. An image,
because a Prometheus or a Grafana is itself run from one: Compose and Docker
mount an image as a directory, a Dockerfile copies from one, and the matrix
gives it a signature without a second copy of those steps. A NuGet package would
sit in the set with no tag to keep in step, and nothing that loads a rule file
restores one. The version, because a rule and the instrument it reads are two
halves of one thing: a rule whose series is missing does not fail, it stays
silent, so the pair that was checked together has to be one a consumer can name.
A version of the rules' own would need a table saying which set each expects,
and somebody to keep it.
**Consequences.** A dashboard edit ships five packages that differ in nothing
but their version, and a change to a block ships an image of the same rules. The
two are pushed by two jobs, so a run that fails in one leaves a version with
half of the pair until its failed jobs are rerun. `check.py` runs in a workflow
of its own, so the image's push does not wait for it: a red one on `main` is
ADR-155's to hear. The version tag is neither a commit nor a referrers tag, so
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)'s
prune keeps every version, as the feed keeps every package: that is what lets an
adopter pin one, and nothing here removes them. The version says nothing of the
hosts: a rule that reads an instrument only the reference domain publishes is in
the image and is silent elsewhere, as §13.10 says. The push and the tag are
first proved on `main`, and whether another repository can pull the image rests
on the package's visibility, a setting no file here holds. **Revisit trigger:**
a stack that loads neither an image nor a file copied from one.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
