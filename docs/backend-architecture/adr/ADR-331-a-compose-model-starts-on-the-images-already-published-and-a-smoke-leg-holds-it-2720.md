# ADR-331 — A change's Compose model starts on the images already published, and a smoke leg holds it to that (#2720), amending ADR-134

**Decision.** The default Compose model on `main` starts on the set of `:main`
images as it stands when the change lands, before any image that change builds
is published, an image the change names for the first time aside. A value the
published image refuses at start, such as a required pair naming a topic it does
not know, therefore lands in the model after the image that accepts it is
published, in a later pull request. `compose.yml`'s `published` job holds every
change to the model to this: it pulls each image the model named before the
change, at
[ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)'s
`main` tag and with no sign-in, builds only the services published nowhere and
the images the change itself names for the first time, and runs `up --wait`.
**Why.** A consumer takes the model from the tip of `main` and the images from
their `main` tags, and the two move apart: the tag moves only once the push
run has built, signed and attested the image, and a leg that fails leaves it
behind until a later run builds that image again. On 2026-12-11 the model
required `order-packed/email` in the commit that taught Notifications the
topic
([ADR-327](ADR-327-an-amended-orders-final-total-is-an-eighth-notice-sent-on-orderpacked-above-revision-zero-2488.md)),
the API's publish leg failed on Sigstore, and a sibling's end-to-end stack met
the new model on the old image, which refused to start. The smoke beside this
job was green, because it builds the hosts from the tree the model is in.
Waiting for the images on a push to `main` was rejected, because it reports
the break only after a sibling can meet it. Moving the tag before the
signature was rejected, because the tag would then name unsigned bytes.
Dropping the refusal was rejected, because a required pair nobody reads is a
duty silently dropped.
**Consequences.** A feature whose model line an older image refuses takes two
pull requests, with a publish between them; a key an older image ignores still
lands beside its code. The job asks about the set as it is when it runs, so a
tag that moves between that run and the merge is not asked about again until
the push run on `main`, and a set left half published by a failed run is
tested only by the next change that runs the workflow. A change that adds a
unit leaves a consumer's pull failing until that image's first publish, and
the job, which builds the image, does not say so. The composite model is not
started this way. A registry outage fails the job on a change that broke
nothing.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
