// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>The projection's column widths, read by the configurations and by the handlers' refusals.</summary>
public static class ProjectionLimits
{
    /// <summary>ISO 4217's code length, as every service's money column holds it.</summary>
    public const int CurrencyLength = 3;

    /// <summary>A UN/CEFACT Recommendation 20 code's length, as Ordering's line holds it.</summary>
    public const int UnitMaxLength = 3;

    /// <summary><c>TaxRate.DecimalPlaces</c>'s value, copied because §4.2 lets the BFF reach no Ordering type.
    /// </summary>
    public const int TaxRateDecimalPlaces = 6;

    /// <summary>Catalog's product-name column width, copied because §4.2 lets the BFF reach no Catalog type.</summary>
    public const int ProductNameMaxLength = 200;

    /// <summary><c>ProductLocalisation.MaxLocaleLength</c>'s value, copied for the same reason.</summary>
    public const int LocaleMaxLength = 35;

    /// <summary><c>ShipmentLimits.MaxTrackingNumberLength</c>'s value, copied for the same reason.</summary>
    public const int TrackingNumberMaxLength = 64;

    /// <summary>Room for the longest of <see cref="CancelOutcomes"/>' members.</summary>
    public const int CancelOutcomeMaxLength = 16;

    /// <summary>Room for a <c>PriceProposalOutcomes</c> code, and for a longer one the open set may gain.</summary>
    public const int PriceOutcomeMaxLength = 32;

    /// <summary><c>PaymentAction.MaxKindLength</c>'s value, copied for the tracking number's reason.</summary>
    public const int PaymentActionKindMaxLength = 16;
}
