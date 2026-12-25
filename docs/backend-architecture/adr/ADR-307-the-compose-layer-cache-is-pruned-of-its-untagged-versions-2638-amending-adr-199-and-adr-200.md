# ADR-307 — The compose layer cache is pruned of its untagged versions (#2638), amending ADR-199 and ADR-200

**Decision.** `tools/ci-cost/ghcr_prune.py` judges the package `LAYER_CACHE`
names in `.github/workflows/compose.yml` beside the packages
[ADR-200](ADR-200-the-prune-takes-its-packages-from-the-image-matrix-1915-amending-adr-199.md)
takes from the image matrix. From that package it deletes every version no tag
names, whatever its age, keeps every tagged one, and reads no manifest:
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)'s
window, newest images and rolled tags do not apply to it. `--unmatrixed` sets
it aside by name.
**Why.** The `layer-cache` job exports each built service's layers with
`mode=max` on every push to `main` that touches the smoke's paths, which
re-points that service's tag and leaves the version it replaced untagged, and
both legs write the tags of the services they share, so those turn over twice
a push. Outside ADR-200's set those versions stayed until someone deleted them
by hand, and `--unmatrixed` reported the cache as a package the matrix dropped,
which the matrix never named. A cache manifest names blobs and never another
manifest, so its tag keeps all it needs, and a version no tag names is one no
build resolves again.
**Consequences.** A build that resolved a tag just before an export moved it,
and reads the replaced manifest after a run deleted it, misses that service's
cache and builds it cold, since a cache that cannot be read does not fail a
build. A second cache package is outside the set until it is named, as ADR-200
says of a dropped image; the suite pins the name to `compose.yml`'s, so a
renamed cache fails it rather than going unjudged. Untagged versions go after
every tagged one in a run, so under the cap a backlog of the cache's takes
several runs.

**Amends**
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md),
whose window, newest images and rolled tags no longer keep a version of the
layer cache, and
[ADR-200](ADR-200-the-prune-takes-its-packages-from-the-image-matrix-1915-amending-adr-199.md),
whose packages are now the matrix's and the layer cache.

**Amended by
[ADR-391](ADR-391-the-prune-shares-its-cap-among-the-packages-and-fails-when-it-falls-behind-3002-amending-adr-199-and-adr-307.md)**,
which gives the cache its own share of a run, so its untagged versions no longer
wait for every other package's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
