namespace Catalog.Domain.Products;

/// <summary>Which of a product's two suspensions a call sets or lifts; a side lifts only its own (ADR-291).</summary>
public enum SuspensionSide
{
    /// <summary>The external system a bound product's source is, or the seller for an unbound one.</summary>
    Source = 1,

    /// <summary>A person on the platform's side, whatever the product's source.</summary>
    Operator = 2
}
