using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales;

public static class SaleErrors
{
    public static readonly Error DocumentNotFound =
        Error.NotFound("exchange.document_not_found", "There is no such document.");

    public static readonly Error NotRefused =
        Error.Rule("exchange.document_not_refused", "Only a refused document is resent or closed.");

    public static readonly Error ProductUnknown =
        Error.Rule(SaleRefusal.ProductUnknown, "A product of the document has no external identifier yet.");

    public static readonly Error TurnLost =
        Error.Rule("exchange.turn_lost", "Another host sends for the location now.");
}
