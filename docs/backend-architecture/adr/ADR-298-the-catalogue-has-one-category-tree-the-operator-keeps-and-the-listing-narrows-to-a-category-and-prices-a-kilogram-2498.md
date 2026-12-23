# ADR-298 — The catalogue has one category tree the operator keeps, and the listing narrows to a category and prices a kilogram (#2498), amending ADR-073, ADR-179 and ADR-295

**Decision.** Catalog keeps one tree of `Category`, each a name on a product
name's rules up to `Category.MaxNameLength` and a parent, null for a root,
created under a parent that exists and never moved, renamed or removed, at most
`Category.MaxLevels` deep and `Category.MaxCategories` in all, a name used once
among a node's children and once among the roots in the column's collation. The
operator grows it through `POST /v1/catalog/categories`,
`CreateCategoryCommand`, under the new permission `catalog:admin`, since every
seller places products in the one tree; anyone reads it through `GET
/v1/catalog/categories`, every node by name in one response, an exception to
[ADR-016](ADR-016-cursor-pagination-by-default.md) that the bound makes. A
seller places one of their products, a draft as a published one and a bound one
by hand, in one category or none through `PUT
/v1/catalog/products/{id}/category`, `CategoriseProductCommand`; a published
product's change raises `ProductCategorisedDomainEvent`, a `Local` row alone on
which `ProductCategoryCacheInvalidator` drops the cached page, on
[ADR-295](ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)'s
terms, and the page and the seller's own read carry `CategoryId`. The listing
takes `category`, which narrows it to the products in that category and every
one under it, read by a recursive common table expression, and an unknown one to
an empty page; `ProductCursor` carries the category beside
[ADR-073](ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)'s
pair, so a cursor minted under another is refused the same way. Each ordering
gains a `(CategoryId, …, Id)` index, and the listing's row gains the unit and
the net content with the `PricePerKilogramOrLitre` the one-product read
computes, through `PricePerMeasureDto.Of`, after the read; each of the public
listing's four indexes includes the three columns, and the seller's, which reads
none of them, does not
([ADR-179](ADR-179-a-listing-orders-index-covers-its-page-and-a-cursors-page-has-its-own-statement-1626.md)).
The cached row's key moves to its next version. No event carries a category
([ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)).
**Why.** A listing a buyer cannot narrow to an aisle is a catalogue only a
search can walk. One tree, not one per seller, is what lets a buyer browse
across sellers, and so it is the operator's to shape: a seller's own write
permission would let any seller rename the aisle every other seller is in. A
node that never moves keeps the tree acyclic with no check, and a fixed depth
keeps the recursion inside SQL Server's default bound. A category reads its
subtree because a buyer in "Lighting" expects the desk lamps under it; the
subtree's seeks are each covered, and the sort is of the subtree's rows, not the
catalogue's. An unknown category is a page with nothing in it, as a search that
matches nothing is, since the tree is public and the caller can read what
exists. The price per kilogram or litre moves into the listing because a buyer
compares it across a list, and computing it after the read keeps the list and
the page from disagreeing.
**Consequences.** A category cannot be renamed, moved or removed until a later
change gives it a command, and a typo in a name stands until then, as does a
tree shaped wrongly. A category's page sorts its subtree's rows past the cursor,
so a very large aisle costs more per page than the whole catalogue's walk does.
A cursor minted before this release has a field fewer and reads as the first
page. `catalog:admin` is a new grant every deployment's realm must make to its
operator, and it covers the category tree alone: the operator's suspension route
stays `catalog:write`'s, as
[ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)
left it, until a change of its own moves it. The seeder's products are in no
category, and an external system's sync cannot place one yet. The gallery and
editing a product's text after publication are #2498's still.

**Amended by
[ADR-300](ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)**:
the gallery is built, so of the last consequence's two only editing a
product's text after publication is #2498's still.

**Amended by
[ADR-301](ADR-301-an-operators-suspension-is-catalogadmins-and-checks-no-owner-2607-amending-adr-074-adr-291-adr-293-and-adr-298.md)**:
`catalog:admin` covers the operator's suspension route too, so the
consequence that it covers the category tree alone no longer holds.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
editing a product's text after publication is built, so neither of the last
consequence's two is #2498's still.

**Amended by
[ADR-376](ADR-376-the-product-listing-and-the-category-tree-are-named-in-the-locale-asked-for-2905.md)**:
a category has a name per locale beside its own, which the operator sets, and
the tree is read in the locale asked for, ordered by the name it shows.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
