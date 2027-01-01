# ADR-458 — The object store goes with the upload it is for (#3032), amending ADR-447

**Decision.** Removing Catalog takes the BFF's upload route with it, and the object store
([ADR-106](ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)) goes
with the route: Compose's store, its set-up, its edge and their volume, `deploy/compose/object-store/`, the check of a
deployed store under `deploy/objectstore/` and its workflow. A file says `Removed with: Catalog` on its first line, a
README or `edge.conf` that does speaks for its directory, and what shares a Compose file with others stands in a marked
block. The charts follow the code, as they do for the BFF's own grant
([ADR-455](ADR-455-the-bffs-own-grant-goes-with-the-last-hop-that-presents-it-3032-amending-adr-454.md)): once no C#
left under `src/BFF` registers what signs an upload, its release states `objectStore.enabled: false` and declares no
such capability. The realm loses `catalog:write`, which nothing left asks for. So ADR-447's part for the object store's
accounts is gone, with `store_check.py accounts`, and the store is judged as a simulator is, by the gate that compares
the mirrored images with those a Compose file pins. The last shard of `ci.yml`'s integration stage may select
`FullyQualifiedName~.` where it is the only one.
**Why.** ADR-447 took Catalog's account out of the store and left the BFF's. With the upload gone too, no account is
left, and a store that starts with none is a container nothing signs for, an edge nothing fetches from and a nightly
workflow asking for secrets nobody has. Product images are all the store ever held. Keeping it for an adopter's own
uploads was rejected, as an idle grant was in ADR-455: its bucket, policies and accounts are written for product images
and their two holders. Marking the route for an account of its own instead was rejected because nothing but Catalog
reads what it uploads. The shard's filter cannot be empty and has nothing to exclude once it is alone, and every test's
full name holds a dot.
**Consequences.** An adopter who stores files of their own writes a store, its accounts and its check, with this
repository's history as the example. A deployed bucket keeps what sellers uploaded until whoever runs it deletes it with
both credential pairs. A second writer to the store has to take it off Catalog's marker, and the Compose model fails
where one waits on a store that went. `removal-build` plants an image no Compose file pins, and the mirror's suite has
to refuse it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
