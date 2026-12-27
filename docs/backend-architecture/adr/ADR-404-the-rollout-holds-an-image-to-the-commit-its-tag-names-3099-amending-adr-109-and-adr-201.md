# ADR-404 — The rollout holds an image to the commit its tag names (#3099), amending ADR-109 and ADR-201

**Decision.** The step of `.github/workflows/deploy.yml` that verifies the
images takes the commit from the tag it was asked for, and holds the workload's
API image and its migrator to it. Each `cosign verify`, of the tag asked for and
of the run's own, passes `--certificate-github-workflow-sha`, and
`gh attestation verify` passes `--source-digest`.
`canary.py attested-image` then reads the provenance that call verified and
refuses it unless one of its subjects has both the digest `cosign verify`
reported and the image name the rollout asked for. `pipeline-gate images` fails
a verify step that leaves any of the three out, or whose commit is not the
workflow's `tag` input.
**Why.** The checks held the workflow and the branch, and every image ever built
on `main` satisfies those, so an older signed image written under a newer
commit's tag verified, and the rollout pinned its digest. The commit is in the
signing certificate and in the provenance already, so nothing new is published.
Both checks take it because each reads a record of its own and either could be
dropped by a later edit. The name needs a check of its own, because a digest is
the same bytes in every package: another service's image of the same commit,
copied under this tag with its signature, has the right workflow, branch and
commit. It is read from the provenance's subject, which `ci.yml` wrote, and not
from the `docker-reference` cosign prints. An empty value for either flag checks
nothing and exits 0, so the gate requires the input itself, and an empty tag is
refused before this step by `canary.py validate-tag`. The commit has a variable
of its own, `COMMIT`, because a later step assigns `TAG` and the gate trusts no
name a line of the workflow assigns.
**Consequences.** A tag that holds another commit's image stops the rollout
before Helm. Images signed before this need no rebuild, since their certificates
and provenance name their commit. A second build of the same commit still
passes, as it should: it is `ci.yml` on `main` building the source the tag
names. Nothing here ties the commit to the newest one, so rolling back to an
older commit by its own tag still works. The record tag
[ADR-201](ADR-201-the-rollout-tags-the-digest-it-verified-so-the-prune-keeps-what-a-release-pins-1915-amending-adr-109-and-adr-199.md)
writes is held to the same commit. Both flags were tried on published images,
where the right commit passed and another was refused; the step as a whole has
not run, for want of a cluster.

**Amends**
[ADR-109](ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)
and
[ADR-201](ADR-201-the-rollout-tags-the-digest-it-verified-so-the-prune-keeps-what-a-release-pins-1915-amending-adr-109-and-adr-199.md):
their claim that an overwritten tag cannot make other bytes roll held for bytes
`ci.yml` had not signed on `main`, and for a tag overwritten after the verify.
It now holds for an older or another signed image as well.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
