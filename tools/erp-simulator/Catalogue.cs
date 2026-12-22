namespace ErpSimulator;

/// <summary>What the simulated ERP holds as it starts, and the one change it makes to each flow.</summary>
/// <remarks>deploy/compose/erp-simulator/README.md says what each is for (§14.1).</remarks>
internal static class Catalogue
{
    public const string Refused = "SIM-REFUSED";
    public const string Slow = "SIM-SLOW";
    public const string Down = "SIM-DOWN";

    private const string Piece = "C62";
    private const string Kilogram = "KGM";

    public static readonly Product[] Products =
    [
        new("SIM-LAMP", "LAMP DESK WALNUT 40W", Piece, ["4006381333931"], true, false),
        new("SIM-MILK", "MILK 3.2 1L", Piece, ["4006381333948"], true, false),
        new("SIM-APPLE", "APPLES RED LOOSE", Kilogram, [], true, false),
        new("SIM-NOT-FOR-SALE", "LAMP DESK OAK 40W", Piece, ["4006381333955"], false, false),
        new("SIM-DELETED", null, null, null, null, true),
        new("SIM-SAME-BARCODE", "LAMP DESK WALNUT 60W", Piece, ["4006381333931"], true, false),
        new(Refused, "GOODS NO SALE POSTS", Piece, ["4006381333962"], true, false),
        new(Slow, "GOODS A SALE POSTS LATE", Piece, ["4006381333979"], true, false)
    ];

    public static readonly Product[] ChangedProducts =
    [
        new("SIM-MILK", "MILK 3.2 1L CARTON", Piece, ["4006381333948", "4006381333986"], true, false),
        new("SIM-NEW", "KETTLE STEEL 1.7L", Piece, ["4006381333993"], true, false)
    ];

    public static readonly Price[] Prices =
    [
        new("SIM-LAMP", 5490, "EUR"),
        new("SIM-MILK", 129, "EUR"),
        new("SIM-APPLE", 349, "EUR"),
        new("SIM-NOT-FOR-SALE", 5990, "EUR"),
        new("SIM-SAME-BARCODE", 6490, "EUR"),
        new(Refused, 1000, "EUR"),
        new(Slow, 1000, "EUR")
    ];

    public static readonly Price[] ChangedPrices = [new("SIM-LAMP", 4990, "EUR"), new("SIM-NEW", 3990, "EUR")];

    // One batch has expired and one expires within a day, whenever the simulator is started.
    public static readonly Dictionary<string, Batch[]> Stock = new(StringComparer.Ordinal)
    {
        ["SHOP-1"] =
        [
            new("SIM-LAMP", "", 10, null),
            new("SIM-MILK", "M-PAST", 6, -1),
            new("SIM-MILK", "M-SOON", 12, 1),
            new("SIM-MILK", "M-LATER", 24, 30),
            new("SIM-APPLE", "", 42.5m, null),
            new(Refused, "", 5, null),
            new(Slow, "", 5, null)
        ],
        ["SHOP-2"] = [new("SIM-LAMP", "", 3, null), new("SIM-MILK", "M-LATER", 8, 30)]
    };

    public static readonly Batch ChangedStock = new("SIM-APPLE", "", 60.25m, null);

    internal sealed record Batch(string ExternalId, string Code, decimal Quantity, int? ExpiresInDays);
}
