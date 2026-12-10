# ADR-221 — Every image's base is pinned to its index digest beside its tag (#2166 item 7)

**Decision.** Every `FROM` in a Dockerfile under `src/` names its base as
`<image>:<tag>@sha256:<digest>`, the digest being that of the multi-platform
index the tag named when the line was written. `pipeline-gate images`
refuses a `FROM` that names a base by its tag alone, a digest with no tag,
or a line the check cannot read; an earlier stage of the same file and
`scratch` name nothing a registry holds and pass. A `# syntax=` directive
names the frontend image BuildKit pulls to parse and run the file, so it is
pinned and checked the same way; no Dependabot entry is counted on to move
it, and it moves by hand. The tag stays because it
is what a reader and Dependabot's `ignore` rules read the version from.
Dependabot's docker entry moves the `aspnet` and `runtime` digests when the
tag is pushed over; the `sdk` image is ignored by that entry and moves by
hand with `global.json` ([§4.4](../04-solution-structure.md)), its digest in
the same edit. The two Dockerfiles outside `src/` build nothing that ships
and keep their tags: the third-party mirror under
`deploy/compose/images/`, and the broker under `deploy/compose/rabbitmq/`,
which Compose and the integration fixtures build and the images matrix does
not
([ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)).
**Why.** The runtime tags, `10.0-noble-chiseled-extra` above all, float:
Microsoft pushes them over for each servicing release and each base-layer
patch. Named by tag, two builds of one commit can ship different bytes, and
nothing in the diff, the review or the pull request's checks shows the move,
because no line changed. [ADR-109](ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)
signs and attests by digest what was built, so it vouches for whatever the
tag held at build time, a re-push included. With the digest in the line, a
moved base is a pull request that builds the images whose base it moves, and
runs the test stages, before it ships, and a build is reproducible from its
commit.
**Consequences.** A patched base no longer reaches the next build on its
own: it waits for the docker entry's scheduled run in `.github/dependabot.yml`
and then for its pull request's review, so a security fix in the runtime
image lands up to a schedule's interval and a review later than a tag would
have taken it, and an unmerged bump is a fix not shipped. The re-pushes one
run finds become one pull request per directory at the newest digest, across
eighteen runtime lines. The build stage keeps its pinned SDK until the next
hand bump, so a re-pushed SDK tag's operating-system patches wait for it;
that stage ships nothing. A pinned `FROM` runs past the 120-column budget,
which no analyser measures for a Dockerfile, and it stays on one line
because the check refuses a continued one.

**Amended by
[ADR-229](ADR-229-a-re-pushed-net-runtime-tag-is-one-pull-request-per-image-across-every-dockerfile-amending-adr-221.md)**:
a re-push of the `aspnet` or `runtime` tag is one pull request per image
across every Dockerfile, not one per directory. This record is otherwise
unchanged.

**Amended by
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)**:
`pipeline-gate images` reads `tests/` beside `src/`, so the conformance image's
Dockerfile under `tests/` is pinned and checked as one under `src/` is, and
Dependabot's docker entry names its directory. This record is otherwise
unchanged.

**Note, 2026-12-10.** Since
[ADR-303](ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md),
`deploy/keycloak/phone-sign-in/Dockerfile` is a third Dockerfile outside
`src/` that builds nothing that ships: its build stage is pinned to its
digest, and its Keycloak stage keeps its tag, as the broker's does.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
