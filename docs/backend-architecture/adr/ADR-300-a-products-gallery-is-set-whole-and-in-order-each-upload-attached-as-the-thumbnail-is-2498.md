# ADR-300 — A product's gallery is images its seller sets whole and in order, each upload attached as the thumbnail is (#2498), amending ADR-106, ADR-295 and ADR-298

**Decision.** `Product` gains `Gallery`: at most `Product.MaxGalleryImages` of
`GalleryImage`, each the object's key under `products/`, the public URL built
from it and a position, and the thumbnail is not one of them. A seller sets it
through `PUT /v1/catalog/products/{id}/gallery`, `SetGalleryCommand`, whose
`ImageKeys` is the whole gallery in order, each entry a key: one the gallery
already holds keeps its image and copies nothing, and an upload's is attached by
`IProductImageStore` exactly as publication attaches the thumbnail
([E.6.11](../appendix-e-reference-domain.md#e611-the-product-image-upload)),
under the same three refusals. An upload named beside the key it was already
attached under is one image named twice, `product.gallery_image_repeated`, and
that and a key's shape and prefix are judged for every key before the first
copy; only the store's own two refusals follow one. An empty list clears the
gallery, and an omitted one is a 400. It is the platform's own member, so a
draft's, a published product's and a bound product's are set by hand alike. On a
published product a change, a reorder included, raises
`ProductGalleryChangedDomainEvent`, which no contract maps, so it stages a
`Local` row alone, on which `ProductGalleryCacheInvalidator` drops the cached
page, as the attribute event's does
([ADR-295](ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)).
`ProductPageDto` carries `Gallery`, the URLs in order, and the seller's own read
each image's key and URL, the key being what a later set names; the cached row's
key moves to its next version. The set locks the product's row before it loads
the product, since it changes only the gallery's rows, which the product's row
version never checks; a concurrent set waits, then reads and replaces the
gallery the first one left.
**Why.**
[ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)
leaves the gallery to Catalog's reads, since no subscriber stores it. A
whole-set write in order is the identifiers' and the attributes' form, and one
verb then covers an add, a removal and a reorder. Naming a held image by its key
rather than its URL keeps every string a request carries a key, so no URL from a
client is ever stored
([ADR-106](ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)),
and `uploads/`' lifecycle rule expires an upload, so a held image cannot be
named by the upload it came from for long. The table is keyed by the product and
the image's key rather than its position, so a reorder updates rows in place.
**Consequences.** ADR-106's attach now runs on an edit as well as on
publication, so a set the store refuses part-way, or whose transaction fails
after its copies, leaves objects in `products/` that no row names, as a failed
publication does, and an image dropped from a gallery stays in the store, since
the product service's credential cannot delete. The lock is held across the
set's copies, so another write to that product waits on the store. The thumbnail
is set at publication alone, and a gallery image is its object only where the
seller names the publication's own upload before `uploads/`' lifecycle rule
expires it; after that, a second upload. The listing shows no gallery. An
external system's sync cannot set one yet, and the seeder's products have none.
Editing a product's text after publication is #2498's still.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
editing a product's text after publication is built, so the last consequence's
last sentence no longer holds.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
