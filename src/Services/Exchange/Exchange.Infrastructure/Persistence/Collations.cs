namespace Exchange.Infrastructure.Persistence;

internal static class Collations
{
    /// <summary>Compares as C#'s ordinal does, which is how Catalog's identifier column compares (ADR-283).</summary>
    public const string Ordinal = "Latin1_General_BIN2";
}
