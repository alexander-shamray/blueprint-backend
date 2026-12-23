# ADR-376 — The product listing and the category tree are named in the locale asked for, and a category has a name per locale (#2905), amending ADR-284 and ADR-298

**Decision.** `GET /v1/catalog/products` and `GET /v1/catalog/categories` take
an optional `locale`. Each row's `Name` is the name stored under that tag, else
under its language subtag, else the product's or the category's own, the order
[ADR-305](ADR-305-the-bff-stores-a-products-name-per-locale-and-the-buyers-order-read-takes-the-callers-locale-2626-amending-adr-284.md)
gives an order line. A `locale` longer than
`ProductLocalisation.MaxLocaleLength` is a field-keyed 400, and any other that
names nothing stored reads the own name. On the listing the locale moves neither
the order nor the cursor: a page is cut first and named after, by one statement
over its rows, a sort by name is by the product's own, and `ProductCursor`
carries no locale. The tree is ordered by the name it shows. A category gains
`Localisations`, at most `Category.MaxLocalisations` of `CategoryLocalisation`,
each a locale on a product localisation's rules and a name on a category name's.
The operator sets them whole through `PUT
/v1/catalog/categories/{id}/localisations`, `LocaliseCategoryCommand`, under
`catalog:admin` and keyed under
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md):
an empty list removes every one and an omitted list is a 400.
**Why.** A page of a list in another language cost one read per product, and a
category could not be shown in one at all. The one-product read sends every
locale because it is one cache entry whatever its readers' locales
([ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md));
neither of these reads is cached, and a list would otherwise carry every name of
every row. The own name keeps the order because each sort's index holds it, and
a localised order would need an index per locale or a sort of the catalogue. The
tree is bounded and read whole, so sorting what it shows costs nothing worth
avoiding. The tag's form is not checked on a read, since a browser may send one
the platform does not store and the fallback already answers it.
**Consequences.** A listing sorted by name and read in a locale is in the order
of names it does not show. A page read in a locale costs one more statement, and
a name set after its rows were read is shown beside them. Two
categories under one parent may be given one name in a locale, since only their
own names are held apart. A reply does not say which locale a name came from. A
category is still never renamed, so its own name keeps its typos
([ADR-298](ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)),
and one is created with no localisations, which a second request adds. The
search's suggestions and its corrected query take no locale: they name what the
index matched, in whichever language that was.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
