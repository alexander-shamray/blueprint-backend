namespace Ordering.Application.Orders.GetSagaState;

/// <summary>§9.6's saga as the process an operator asks about: its name, and what a state is owed (ADR-277).</summary>
public static class OrderFulfilmentProcess
{
    public const string Name = "order-fulfilment";

    /// <summary>The answers an instance is still owed; every one listed is outstanding.</summary>
    /// <remarks>By name, since the machine's states are the Infrastructure layer's (§4.2). A state this release
    /// does not know, one a newer release wrote beside it (§15.5), is owed nothing it can name.</remarks>
    public static IReadOnlyList<string> WaitsFor(
        string state,
        bool paymentVerdictOutstanding,
        bool stockReleaseSettled,
        bool cancellationObserved,
        bool priceCheckPending) =>
        state switch
        {
            // An observed cancellation withholds the step the state would take next, so its own copy of the event is
            // what moves it (§9.6).
            "AwaitingStock" => [cancellationObserved ? Waits.OrderCancellation : Waits.StockReservation],
            "AwaitingPayment" when !cancellationObserved && priceCheckPending =>
                [Waits.PaymentVerdict, Waits.PriceCheck],
            "AwaitingPayment" when !cancellationObserved => [Waits.PaymentVerdict],
            "AwaitingPayment" when paymentVerdictOutstanding => [Waits.PaymentVerdict, Waits.OrderCancellation],
            "AwaitingPayment" => [Waits.OrderCancellation],
            // Payments answers with the attempt's end, or with its verdict where the customer paid first.
            "EndingPayment" when !cancellationObserved => [Waits.PaymentEnd],
            "EndingPayment" when paymentVerdictOutstanding => [Waits.PaymentEnd, Waits.OrderCancellation],
            "EndingPayment" => [Waits.OrderCancellation],
            "AwaitingPrice" => [cancellationObserved ? Waits.OrderCancellation : Waits.NewPrice],
            "AwaitingConfirmation" => [Waits.OrderConfirmation],
            "Confirmed" => [Waits.Despatch],
            // Its two halves settle in either order (ADR-025).
            "Compensating" =>
            [
                .. stockReleaseSettled ? Array.Empty<string>() : [Waits.StockRelease],
                .. paymentVerdictOutstanding ? [Waits.PaymentVerdict] : Array.Empty<string>()
            ],
            _ => []
        };

    /// <summary>The codes <c>waitsFor</c> answers with, spelt as the cancellation reasons are.</summary>
    public static class Waits
    {
        public const string StockReservation = "stock_reservation";
        public const string PaymentVerdict = "payment_verdict";
        public const string PriceCheck = "price_check";
        public const string PaymentEnd = "payment_end";
        public const string NewPrice = "new_price";
        public const string OrderConfirmation = "order_confirmation";
        public const string Despatch = "despatch";
        public const string StockRelease = "stock_release";
        public const string OrderCancellation = "order_cancellation";
    }
}
