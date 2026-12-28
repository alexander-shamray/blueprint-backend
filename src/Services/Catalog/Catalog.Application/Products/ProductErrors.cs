using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products;

/// <summary>Every <see cref="Error"/> Catalog's product slice returns, constructed here alone (§10.5).</summary>
public static class ProductErrors
{
    public static readonly Error NotFound = Error.NotFound("product.not_found", "No product with that id.");

    /// <summary>A product keeps the currency it was published in (<c>Product.ChangePrice</c>).</summary>
    public static readonly Error CurrencyFixed =
        Error.Rule("product.currency_fixed", "A product's price cannot change currency.");

    /// <summary>A withdrawal is final, so neither a second one nor a price change follows it (ADR-074).</summary>
    public static readonly Error Withdrawn = Error.Rule("product.withdrawn", "The product has been withdrawn.");

    /// <summary>The refusal that names the owner of what a bound product's caller tried to change (ADR-283).</summary>
    public static readonly Error OwnedBySource =
        Error.Rule(
            "product.owned_by_source",
            "The external system this product is bound to owns its price, external identifier, barcodes, " +
            "accounting name and source suspension, so they are changed there.");

    /// <summary>Neither suspension route takes a draft, which is for sale to nobody (ADR-293).</summary>
    public static readonly Error Draft = Error.Rule("product.draft", "The product is a draft and is not published.");

    /// <summary>Bound, the seller's own source suspension would have no route left to lift it (ADR-293).</summary>
    public static readonly Error SourceSuspended =
        Error.Rule("product.source_suspended", "Lift the product's source suspension before binding it.");

    /// <summary>A draft is published once (ADR-293).</summary>
    public static readonly Error AlreadyPublished =
        Error.Rule("product.already_published", "The product is already published.");

    /// <summary>A seller lists a bounded number, since every replica's search holds each (ADR-392).</summary>
    public static readonly Error ListingFull =
        Error.Rule(
            "product.listing_full",
            $"A seller lists at most {Product.MaxListedPerSeller} products; withdraw one to publish another.");

    /// <summary>A seller keeps a bounded number of drafts, by hand and by import alike (ADR-405).</summary>
    public static readonly Error DraftsFull =
        Error.Rule(
            "product.drafts_full",
            $"A seller has at most {Product.MaxDraftsPerSeller} drafts; publish or withdraw one to add another.");

    /// <summary>Orders are already taxed in the category a published product names (ADR-340).</summary>
    public static readonly Error TaxCategoryFixed =
        Error.Rule("product.tax_category_fixed", "A published product's tax category cannot change once named.");

    /// <summary>A draft is published with a price, which its seller sets first (ADR-293).</summary>
    public static readonly Error PriceMissing =
        Error.Rule("product.price_missing", "The draft has no price, so it cannot be published.");

    /// <summary>A signed-in caller's product must have a seller, since no caller could write one with none.</summary>
    public static readonly Error NoSeller =
        Error.Rule("product.no_seller", "Only a caller whose subject names a seller can draft or publish a product.");

    /// <summary>Withdrawn products keep theirs, so an identifier names one product for good (ADR-283).</summary>
    public static readonly Error ExternalIdTaken =
        Error.Rule("product.external_id_taken", "Another of this seller's products has that external identifier.");

    /// <summary>Not the shape the BFF mints, or under another seller's prefix (§10.8).</summary>
    public static readonly Error ImageKeyInvalid =
        Error.Rule("product.image_key_invalid", "The image key is not one this seller's upload returned.");

    /// <summary>Nothing at the key: the upload was never made, was refused, or has expired (§10.8).</summary>
    public static readonly Error ImageNotUploaded =
        Error.Rule("product.image_not_uploaded", "No image has been uploaded under that key.");

    /// <summary>The bytes could not be verified as the image their declared type says they are (§10.8).</summary>
    public static readonly Error ImageNotAnImage =
        Error.Rule(
            "product.image_not_an_image",
            "The uploaded file could not be verified as the image its content type declares.");

    /// <summary>An upload sent beside the key it was attached under: one image, named twice (ADR-300).</summary>
    public static readonly Error GalleryImageRepeated =
        Error.Rule("product.gallery_image_repeated", "The gallery names one image twice.");

    /// <summary>A rule failure and not a 404: the route's product was found, and the body named the category.</summary>
    public static readonly Error CategoryNotFound =
        Error.Rule("product.category_not_found", "No category with that id.");

    /// <summary>One code for both writes, since either can be the one that crosses the other (ADR-299).</summary>
    public static readonly Error MarginNotShorterThanShelfLife =
        Error.Rule(
            "product.margin_not_shorter_than_shelf_life",
            "The sale margin must be shorter than the product's shelf life, or no batch of it is ever sold.");

    /// <summary>One code whichever barcode it was, since the code is a metric's dimension (§10.5).</summary>
    public static Error BarcodeTaken(string barcode) =>
        Error.Rule("product.barcode_taken", $"Another of this seller's products has the barcode '{barcode}'.");

    /// <summary>The rest are an import's alone, each the reason one record is refused (ADR-362).</summary>
    public static readonly Error ExternalIdInvalid =
        Error.Rule(
            "product.external_id_invalid",
            "The external identifier is empty, too long, or not visible characters with no space at either end.");

    public static readonly Error ExternalIdRepeated =
        Error.Rule("product.external_id_repeated", "An earlier record of the same call has that external identifier.");

    public static readonly Error AccountingNameInvalid =
        Error.Rule(
            "product.accounting_name_invalid",
            "The accounting name is empty, too long, or not visible characters with no space at either end.");

    public static readonly Error BarcodesInvalid =
        Error.Rule(
            "product.barcodes_invalid",
            "There are too many barcodes, or one is empty, too long, or not visible characters with no space at " +
            "either end.");

    public static readonly Error UnitUnlisted =
        Error.Rule("product.unit_unlisted", "The unit is not one the platform lists.");

    /// <summary>A product is sold in the unit it was published in (ADR-268).</summary>
    public static readonly Error UnitFixed =
        Error.Rule("product.unit_fixed", "A published product's unit cannot change.");

    public static readonly Error CurrencyInvalid =
        Error.Rule("product.currency_invalid", "The currency is not a three-letter code.");

    public static readonly Error AmountInvalid =
        Error.Rule("product.amount_invalid", "The amount is negative, or more than a price can hold.");
}
