using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Ordering.Application.Fulfilment;
using Shouldly;
using Xunit;
using static Ordering.Application.Tests.FulfilmentHappenings;

namespace Ordering.Application.Tests;

/// <summary>What an order's fulfilment decides about each event, asked with no bus, no clock and no store
/// (§9.6).</summary>
/// <remarks>Whole decisions are compared, so a field moved or an effect added by the way fails too (ADR-442).</remarks>
public sealed class OrderFulfilmentDecisionsTests
{
    private static readonly DateTimeOffset Now = SagaContracts.Occurred.AddHours(1);

    private static readonly DateTimeOffset HeldUntil = Now.AddMinutes(30);

    private static readonly DateTimeOffset Limit = Now.AddMinutes(60);

    private static readonly SendCommand ReleaseTheStock =
        new(FulfilmentService.Inventory, new ReleaseStock(Order));

    private static readonly ArmTimer ArmRelease = new(FulfilmentTimer.Release, Delays.Release);

    private static readonly Finish Done = new();

    // The order's own answer about its price, delivered again or late, which moves nothing where it is ignored.
    private static readonly string[] PriceAnswers =
        ["OrderPriceHoldExtended", "OrderPricesMoved", "OrderPriceProposed", "OrderRepriced"];

    public static TheoryData<string, string[], string[]> Answers => new()
    {
        { "Initial", ["OrderPlaced"], [] },
        {
            "AwaitingStock",
            ["StockReserved", "StockReservationFailed", "OrderCancelled", "StockReleased", "StockTimeout.Received"],
            []
        },
        {
            "AwaitingPayment",
            [
                "PaymentAuthorised",
                "PaymentDeclined",
                "OrderCancelled",
                "StockReleased",
                "OrderPriceHoldExtended",
                "OrderPricesMoved",
                "PaymentTimeout.Received"
            ],
            [
                "StockReserved",
                "PaymentAttemptEnded",
                "OrderPriceProposed",
                "OrderRepriced",
                "PaymentEndTimeout.Received",
                "PriceTimeout.Received"
            ]
        },
        {
            "EndingPayment",
            [
                "PaymentAuthorised",
                "PaymentDeclined",
                "OrderCancelled",
                "StockReleased",
                "PaymentAttemptEnded",
                "PaymentEndTimeout.Received"
            ],
            ["StockReserved", .. PriceAnswers, "PaymentTimeout.Received", "PriceTimeout.Received"]
        },
        {
            "AwaitingPrice",
            ["OrderCancelled", "StockReleased", "OrderPriceProposed", "OrderRepriced", "PriceTimeout.Received"],
            [
                "StockReserved",
                "OrderPriceHoldExtended",
                "OrderPricesMoved",
                "PaymentAttemptEnded",
                "PaymentTimeout.Received",
                "PaymentEndTimeout.Received"
            ]
        },
        {
            "AwaitingConfirmation",
            ["OrderConfirmed", "OrderCancelled", "ShipmentDispatched", "StockReleased", "ConfirmationTimeout.Received"],
            ["StockReserved", .. PriceAnswers, "PaymentAttemptEnded"]
        },
        {
            "Confirmed",
            ["OrderCancelled", "ShipmentDispatched", "StockReleased", "DespatchTimeout.Received"],
            ["OrderConfirmed", "StockReserved", .. PriceAnswers, "PaymentAttemptEnded"]
        },
        {
            "Compensating",
            [
                "StockReleased",
                "PaymentAuthorised",
                "PaymentDeclined",
                "PaymentAttemptEnded",
                "OrderConfirmed",
                "ShipmentDispatched",
                "ReleaseTimeout.Received",
                "PaymentTimeout.Received"
            ],
            [
                "OrderCancelled",
                "StockReserved",
                "StockReservationFailed",
                .. PriceAnswers,
                "PaymentEndTimeout.Received",
                "PriceTimeout.Received"
            ]
        }
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public void Every_event_is_taken_ignored_or_refused_in_every_stage(string stage, string[] taken, string[] ignored)
    {
        FulfilmentStage at = Enum.Parse<FulfilmentStage>(stage);
        Dictionary<string, FulfilmentAnswer> expected = All.Keys.ToDictionary(
            name => name,
            name => taken.Contains(name) ? FulfilmentAnswer.Taken
                : ignored.Contains(name) ? FulfilmentAnswer.Ignored
                : FulfilmentAnswer.Refused);

        All.Keys.ToDictionary(name => name, name => Answer(at, name)).ShouldBe(expected);
    }

    [Fact]
    public void Every_stage_is_in_the_table_of_answers() =>
        Answers.Select(row => row.Data.Item1).ShouldBe(Enum.GetNames<FulfilmentStage>(), ignoreOrder: true);

    [Theory]
    [MemberData(nameof(Answers))]
    [Covers("AwaitingPayment", "StockReserved")]
    [Covers("AwaitingPayment", "PaymentAttemptEnded")]
    [Covers("AwaitingPayment", "OrderPriceProposed")]
    [Covers("AwaitingPayment", "OrderRepriced")]
    [Covers("AwaitingPayment", "PaymentEndTimeout.Received")]
    [Covers("AwaitingPayment", "PriceTimeout.Received")]
    [Covers("EndingPayment", "StockReserved")]
    [Covers("EndingPayment", "OrderPriceHoldExtended")]
    [Covers("EndingPayment", "OrderPricesMoved")]
    [Covers("EndingPayment", "OrderPriceProposed")]
    [Covers("EndingPayment", "OrderRepriced")]
    [Covers("EndingPayment", "PaymentTimeout.Received")]
    [Covers("EndingPayment", "PriceTimeout.Received")]
    [Covers("AwaitingPrice", "StockReserved")]
    [Covers("AwaitingPrice", "OrderPriceHoldExtended")]
    [Covers("AwaitingPrice", "OrderPricesMoved")]
    [Covers("AwaitingPrice", "PaymentAttemptEnded")]
    [Covers("AwaitingPrice", "PaymentTimeout.Received")]
    [Covers("AwaitingPrice", "PaymentEndTimeout.Received")]
    [Covers("AwaitingConfirmation", "StockReserved")]
    [Covers("AwaitingConfirmation", "OrderPriceHoldExtended")]
    [Covers("AwaitingConfirmation", "OrderPricesMoved")]
    [Covers("AwaitingConfirmation", "OrderPriceProposed")]
    [Covers("AwaitingConfirmation", "OrderRepriced")]
    [Covers("AwaitingConfirmation", "PaymentAttemptEnded")]
    [Covers("Confirmed", "OrderConfirmed")]
    [Covers("Confirmed", "StockReserved")]
    [Covers("Confirmed", "OrderPriceHoldExtended")]
    [Covers("Confirmed", "OrderPricesMoved")]
    [Covers("Confirmed", "OrderPriceProposed")]
    [Covers("Confirmed", "OrderRepriced")]
    [Covers("Confirmed", "PaymentAttemptEnded")]
    [Covers("Compensating", "OrderPriceHoldExtended")]
    [Covers("Compensating", "OrderPricesMoved")]
    [Covers("Compensating", "OrderPriceProposed")]
    [Covers("Compensating", "OrderRepriced")]
    [Covers("Compensating", "PaymentEndTimeout.Received")]
    [Covers("Compensating", "PriceTimeout.Received")]
    public void An_event_that_is_not_taken_changes_nothing(string stage, string[] taken, string[] ignored)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage));
        ignored.ShouldAllBe(name => All.ContainsKey(name));

        foreach (string name in All.Keys.Except(taken))
        {
            FulfilmentDecision decision = Decide(order, All[name]);

            decision.Order.ShouldBe(order, name);
            decision.Effects.ShouldBeEmpty(name);
        }
    }

    [Fact]
    public void A_placed_order_asks_for_its_stock_and_keeps_what_it_will_need()
    {
        OrderPlaced placed = SagaContracts.OrderPlaced(Order, OrderFulfilmentSagaHarness.Customer) with
        {
            PriceHeldUntil = HeldUntil,
            PriceLimit = Limit
        };

        FulfilmentDecision decision = Decide(new() { OrderId = Order, Stage = FulfilmentStage.Initial }, placed);

        decision.Order.ShouldBe(
            At(FulfilmentStage.AwaitingStock) with
            {
                StageEnteredAt = Now,
                PriceHeldUntil = HeldUntil,
                PriceLimit = Limit
            });
        decision.Effects.Count.ShouldBe(2);
        decision.Effects[0].ShouldBe(new ArmTimer(FulfilmentTimer.Stock, Delays.Stock));
        SendCommand send = decision.Effects[1].ShouldBeOfType<SendCommand>();
        send.To.ShouldBe(FulfilmentService.Inventory);
        ReserveStock reserve = send.Command.ShouldBeOfType<ReserveStock>();
        reserve.OrderId.ShouldBe(Order);
        reserve.Lines.ShouldBe([new StockLine(SagaContracts.Product, 1.25m)]);
    }

    [Fact]
    public void A_line_that_names_its_location_is_reserved_there()
    {
        var location = Guid.Parse("0b6a1e2d-3c40-4c53-9a2f-6f0b1f7e0d4f");
        OrderPlaced placed = SagaContracts.OrderPlaced(Order, OrderFulfilmentSagaHarness.Customer);

        Decide(
            new() { OrderId = Order, Stage = FulfilmentStage.Initial },
            placed with { Lines = [placed.Lines[0] with { LocationId = location }] })
            .Effects[1]
            .ShouldBeOfType<SendCommand>()
            .Command
            .ShouldBeOfType<ReserveStock>()
            .Lines
            .ShouldHaveSingleItem()
            .LocationId
            .ShouldBe(location);
    }

    [Fact]
    public void Reserved_stock_asks_for_the_payment_and_waits_its_usual_time()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingStock) with { AuthorisationAmount = 150m };

        ShouldDo(
            Decide(order, All["StockReserved"]),
            Entered(order, FulfilmentStage.AwaitingPayment) with { PaymentVerdictOutstanding = true },
            new DisarmTimer(FulfilmentTimer.Stock),
            new SendCommand(FulfilmentService.Payments, new AuthorisePayment(Order, 150m, SagaContracts.Currency)),
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment));
    }

    [Fact]
    public void An_order_an_older_release_started_is_authorised_for_its_total()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingStock) with { AuthorisationAmount = null };

        Decide(order, All["StockReserved"])
            .Effects
            .ShouldContain(new SendCommand(
                FulfilmentService.Payments,
                new AuthorisePayment(Order, SagaContracts.Total, SagaContracts.Currency)));
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(-1, 0)]
    public void A_held_price_is_waited_for_until_it_ends_and_never_a_negative_time(int minutes, int expected)
    {
        DateTimeOffset ends = Now.AddMinutes(minutes);
        FulfilmentDecision decision =
            Decide(At(FulfilmentStage.AwaitingStock) with { PriceHeldUntil = ends }, All["StockReserved"]);

        decision.Order.PaymentWaitEndsAt.ShouldBe(ends);
        decision.Effects[^1].ShouldBe(
            new ArmTimer(FulfilmentTimer.Payment, TimeSpan.FromMinutes(expected), ends));
    }

    [Fact]
    public void Reserved_stock_asks_for_no_payment_once_a_cancellation_is_observed()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingStock) with { CancellationObserved = true };

        ShouldDo(Decide(order, All["StockReserved"]), order);
    }

    [Fact]
    public void No_stock_cancels_the_order_for_its_own_reason()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingStock);

        ShouldDo(
            Decide(order, All["StockReservationFailed"]),
            order,
            new DisarmTimer(FulfilmentTimer.Stock),
            Cancel(CancelReasons.OutOfStock),
            Done);
        ShouldDo(Decide(order, All["StockTimeout.Received"]), order, Cancel(CancelReasons.StockTimeout), Done);
    }

    [Theory]
    [InlineData("AwaitingStock", FulfilmentTimer.Stock)]
    [InlineData("AwaitingPayment", FulfilmentTimer.PaymentEnd)]
    [InlineData("EndingPayment", FulfilmentTimer.PaymentEnd)]
    [InlineData("AwaitingPrice", FulfilmentTimer.Price)]
    [InlineData("AwaitingConfirmation", FulfilmentTimer.Confirmation)]
    [Covers("AwaitingConfirmation", "OrderCancelled")]
    public void A_cancellation_before_the_order_is_confirmed_gives_the_stock_back(string stage, FulfilmentTimer waited)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with { PaymentVerdictOutstanding = true };

        ShouldDo(
            Decide(order, All["OrderCancelled"]),
            Compensating(order, CancelReasons.CustomerRequest),
            new DisarmTimer(waited),
            ReleaseTheStock,
            ArmRelease);
    }

    [Theory]
    [InlineData("AwaitingStock", CancelReasons.OutOfStock)]
    [InlineData("AwaitingPayment", CancelReasons.OutOfStock)]
    [InlineData("EndingPayment", CancelReasons.OutOfStock)]
    [InlineData("AwaitingPrice", CancelReasons.PriceDeclined)]
    [InlineData("AwaitingPrice", CancelReasons.PriceUnanswered)]
    [InlineData("AwaitingConfirmation", CancelReasons.OutOfStock)]
    public void A_cancellations_own_reason_is_the_one_the_order_ends_with(string stage, string reason)
    {
        FulfilmentDecision cancelled = Decide(
            At(Enum.Parse<FulfilmentStage>(stage)),
            SagaContracts.OrderCancelled(Order, OrderFulfilmentSagaHarness.Customer, reason));

        cancelled.Order.CancelReason.ShouldBe(reason);
        Decide(cancelled.Order, All["StockReleased"]).Effects.ShouldContain(Cancel(reason));
        Decide(cancelled.Order, All["ReleaseTimeout.Received"]).Effects.ShouldContain(Cancel(reason));
    }

    [Theory]
    [InlineData("AwaitingPayment")]
    [InlineData("EndingPayment")]
    public void A_cancellation_waits_the_usual_time_for_the_verdict_where_the_price_was_held(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with
        {
            PriceHeldUntil = HeldUntil,
            PaymentWaitEndsAt = HeldUntil
        };
        DateTimeOffset ends = Now + Delays.Payment;

        ShouldDo(
            Decide(order, All["OrderCancelled"]),
            Compensating(order, CancelReasons.CustomerRequest) with { PaymentWaitEndsAt = ends },
            new DisarmTimer(FulfilmentTimer.PaymentEnd),
            ReleaseTheStock,
            ArmRelease,
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment, ends));
    }

    [Theory]
    [InlineData("AwaitingStock")]
    [InlineData("AwaitingPayment")]
    [InlineData("EndingPayment")]
    [InlineData("AwaitingPrice")]
    [InlineData("AwaitingConfirmation")]
    [InlineData("Confirmed")]
    [Covers("AwaitingStock", "StockReleased")]
    [Covers("AwaitingPayment", "StockReleased")]
    [Covers("EndingPayment", "StockReleased")]
    [Covers("AwaitingPrice", "StockReleased")]
    [Covers("AwaitingConfirmation", "StockReleased")]
    [Covers("Confirmed", "StockReleased")]
    public void A_release_nobody_asked_for_is_remembered_as_a_cancellation(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage));

        ShouldDo(Decide(order, All["StockReleased"]), order with { CancellationObserved = true });
    }

    [Theory]
    [InlineData("AwaitingPayment")]
    [InlineData("EndingPayment")]
    public void An_authorisation_confirms_the_order(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with { PaymentVerdictOutstanding = true };

        ShouldDo(
            Decide(order, SagaContracts.PaymentAuthorised(Order, "psp-ref") with { Amount = 142.98m }),
            Entered(order, FulfilmentStage.AwaitingConfirmation) with { PaymentVerdictOutstanding = false },
            new DisarmTimer(FulfilmentTimer.Payment),
            new DisarmTimer(FulfilmentTimer.PaymentEnd),
            new SendCommand(
                FulfilmentService.Ordering,
                new ConfirmOrder(Order, "psp-ref") { HeldAmount = 142.98m }),
            new ArmTimer(FulfilmentTimer.Confirmation, Delays.Confirmation));
    }

    [Theory]
    [InlineData("AwaitingPayment")]
    [InlineData("EndingPayment")]
    public void An_authorisation_after_an_observed_cancellation_is_a_review_and_the_wait_stays(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with
        {
            PaymentVerdictOutstanding = true,
            CancellationObserved = true
        };

        ShouldDo(
            Decide(order, All["PaymentAuthorised"]),
            order with { PaymentVerdictOutstanding = false },
            Review(ReviewReasons.PaymentAuthorisedDuringCompensation));
    }

    [Theory]
    [InlineData("AwaitingPayment")]
    [InlineData("EndingPayment")]
    [Covers("EndingPayment", "PaymentDeclined")]
    public void A_decline_gives_the_stock_back(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with { PaymentVerdictOutstanding = true };

        ShouldDo(
            Decide(order, All["PaymentDeclined"]),
            Compensating(order, CancelReasons.PaymentDeclined) with { PaymentVerdictOutstanding = false },
            new DisarmTimer(FulfilmentTimer.Payment),
            new DisarmTimer(FulfilmentTimer.PaymentEnd),
            ReleaseTheStock,
            ArmRelease);
    }

    [Fact]
    public void A_payment_wait_with_no_price_held_ends_in_compensation_and_the_verdict_stays_owed()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingPayment) with { PaymentVerdictOutstanding = true };

        ShouldDo(
            Decide(order, All["PaymentTimeout.Received"]),
            Compensating(order, CancelReasons.PaymentTimeout),
            ReleaseTheStock,
            ArmRelease,
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment));
    }

    [Theory]
    [InlineData(60, 15)]
    [InlineData(5, 5)]
    public void A_held_prices_end_asks_the_order_and_waits_no_longer_than_its_limit(int limit, int expected)
    {
        OrderFulfilment order = Held() with { PaymentWaitEndsAt = Now, PriceLimit = Now.AddMinutes(limit) };
        DateTimeOffset ends = Now.AddMinutes(expected);

        ShouldDo(
            Decide(order, new TimerRanOut(FulfilmentTimer.Payment, Now)),
            order with { PriceCheckPending = true, PaymentWaitEndsAt = ends },
            new SendCommand(FulfilmentService.Ordering, new CheckHeldPrices(Order, 1)),
            new ArmTimer(FulfilmentTimer.Payment, TimeSpan.FromMinutes(expected), ends));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_held_prices_end_is_a_timeout_where_it_was_asked_or_a_cancellation_observed(bool asked, bool cancelled)
    {
        OrderFulfilment order = Held() with { PriceCheckPending = asked, CancellationObserved = cancelled };
        DateTimeOffset ends = Now + Delays.Payment;

        ShouldDo(
            Decide(order, new TimerRanOut(FulfilmentTimer.Payment, HeldUntil)),
            Compensating(order, CancelReasons.PaymentTimeout) with { PaymentWaitEndsAt = ends },
            ReleaseTheStock,
            ArmRelease,
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment, ends));
    }

    [Theory]
    [InlineData("AwaitingPayment", FulfilmentTimer.Payment)]
    [InlineData("EndingPayment", FulfilmentTimer.PaymentEnd)]
    [InlineData("AwaitingPrice", FulfilmentTimer.Price)]
    [InlineData("Compensating", FulfilmentTimer.Payment)]
    public void A_timer_armed_for_another_instant_says_nothing(string stage, FulfilmentTimer timer)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with
        {
            PaymentVerdictOutstanding = true,
            StockReleaseSettled = true,
            PaymentWaitEndsAt = HeldUntil,
            PaymentEndWaitEndsAt = HeldUntil,
            PriceWaitEndsAt = HeldUntil
        };

        ShouldDo(Decide(order, new TimerRanOut(timer, HeldUntil.AddMinutes(-5))), order);
    }

    [Fact]
    public void A_longer_hold_moves_the_wait_and_asks_for_the_same_payment_again()
    {
        OrderFulfilment order = Held() with { PriceCheckPending = true, PaymentAttempt = 2 };
        DateTimeOffset extended = HeldUntil.AddMinutes(10);

        ShouldDo(
            Decide(order, SagaContracts.OrderPriceHoldExtended(Order, extended, attempt: 2)),
            order with { PriceHeldUntil = extended, PaymentWaitEndsAt = extended, PriceCheckPending = false },
            AuthoriseAttempt(SagaContracts.Total, 2),
            new ArmTimer(FulfilmentTimer.Payment, TimeSpan.FromMinutes(40), extended));
    }

    [Fact]
    public void A_hold_that_is_no_longer_or_for_another_attempt_or_too_late_moves_nothing()
    {
        OrderFulfilment order = Held();
        OrderFulfilment cancelled = order with { CancellationObserved = true };

        ShouldDo(Decide(order, SagaContracts.OrderPriceHoldExtended(Order, HeldUntil)), order);
        ShouldDo(Decide(order, SagaContracts.OrderPriceHoldExtended(Order, Limit, attempt: 2)), order);
        ShouldDo(Decide(cancelled, SagaContracts.OrderPriceHoldExtended(Order, Limit)), cancelled);
    }

    [Theory]
    [InlineData(60, 15)]
    [InlineData(5, 5)]
    [InlineData(0, 1)]
    public void Moved_prices_end_the_attempt_by_the_limit_and_never_under_a_minute(int limit, int expected)
    {
        OrderFulfilment order = Held() with { PriceCheckPending = true, PriceLimit = Now.AddMinutes(limit) };
        DateTimeOffset ends = Now.AddMinutes(expected);

        ShouldDo(
            Decide(order, SagaContracts.OrderPricesMoved(Order)),
            Entered(order, FulfilmentStage.EndingPayment) with
            {
                PriceCheckPending = false,
                PaymentEndWaitEndsAt = ends
            },
            new DisarmTimer(FulfilmentTimer.Payment),
            new SendCommand(FulfilmentService.Payments, new EndPaymentAttempt(Order, 1)),
            new ArmTimer(FulfilmentTimer.PaymentEnd, TimeSpan.FromMinutes(expected), ends));
    }

    [Fact]
    public void Moved_prices_nobody_asked_about_or_of_another_attempt_move_nothing()
    {
        OrderFulfilment asked = Held() with { PriceCheckPending = true };

        ShouldDo(Decide(Held(), SagaContracts.OrderPricesMoved(Order)), Held());
        ShouldDo(Decide(asked, SagaContracts.OrderPricesMoved(Order, attempt: 2)), asked);
    }

    [Fact]
    public void Moved_prices_after_an_observed_cancellation_end_as_a_timeout()
    {
        OrderFulfilment order = Held() with { PriceCheckPending = true, CancellationObserved = true };
        DateTimeOffset ends = Now + Delays.Payment;

        ShouldDo(
            Decide(order, SagaContracts.OrderPricesMoved(Order)),
            Compensating(order, CancelReasons.PaymentTimeout) with { PaymentWaitEndsAt = ends },
            ReleaseTheStock,
            ArmRelease,
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment, ends));
    }

    [Fact]
    public void An_ended_attempt_asks_for_the_new_price_and_waits_until_the_limit()
    {
        OrderFulfilment order = Ending();

        ShouldDo(
            Decide(order, SagaContracts.PaymentAttemptEnded(Order)),
            Entered(order, FulfilmentStage.AwaitingPrice) with
            {
                PaymentVerdictOutstanding = false,
                PriceWaitEndsAt = Limit
            },
            new DisarmTimer(FulfilmentTimer.PaymentEnd),
            new SendCommand(FulfilmentService.Ordering, new RepriceOrder(Order, 2)),
            new ArmTimer(FulfilmentTimer.Price, TimeSpan.FromMinutes(60), Limit));
    }

    [Fact]
    public void An_ended_attempt_with_no_limit_waits_the_usual_time_for_the_price() =>
        Decide(Ending() with { PriceLimit = null }, SagaContracts.PaymentAttemptEnded(Order))
            .Effects[^1]
            .ShouldBe(new ArmTimer(FulfilmentTimer.Price, Delays.Payment));

    [Fact]
    public void An_ended_attempt_after_an_observed_cancellation_owes_only_the_stock()
    {
        OrderFulfilment order = Ending() with { CancellationObserved = true };

        ShouldDo(
            Decide(order, SagaContracts.PaymentAttemptEnded(Order)),
            Compensating(order, CancelReasons.PaymentTimeout) with { PaymentVerdictOutstanding = false },
            new DisarmTimer(FulfilmentTimer.PaymentEnd),
            ReleaseTheStock,
            ArmRelease);
    }

    [Theory]
    [InlineData("EndingPayment")]
    [InlineData("Compensating")]
    public void Another_attempts_end_says_nothing_of_this_one(string stage)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage)) with
        {
            PaymentAttempt = 2,
            PaymentVerdictOutstanding = true,
            StockReleaseSettled = true
        };

        ShouldDo(Decide(order, SagaContracts.PaymentAttemptEnded(Order, attempt: 1)), order);
    }

    [Fact]
    public void A_later_attempt_is_asked_about_ended_and_followed_as_the_first_is()
    {
        OrderFulfilment held = Held() with { PaymentAttempt = 2 };

        Decide(held, new TimerRanOut(FulfilmentTimer.Payment, HeldUntil))
            .Effects
            .ShouldContain(new SendCommand(FulfilmentService.Ordering, new CheckHeldPrices(Order, 2)));
        Decide(held with { PriceCheckPending = true }, SagaContracts.OrderPricesMoved(Order, attempt: 2))
            .Effects
            .ShouldContain(new SendCommand(FulfilmentService.Payments, new EndPaymentAttempt(Order, 2)));
        Decide(Ending() with { PaymentAttempt = 2 }, SagaContracts.PaymentAttemptEnded(Order, attempt: 2))
            .Effects
            .ShouldContain(new SendCommand(FulfilmentService.Ordering, new RepriceOrder(Order, 3)));

        OrderFulfilment pricing = Pricing() with { PaymentAttempt = 2 };

        Decide(pricing, new TimerRanOut(FulfilmentTimer.Price, Limit))
            .Effects
            .ShouldContain(new SendCommand(FulfilmentService.Ordering, new ExpirePriceWait(Order, 2)));
        Decide(pricing, SagaContracts.OrderRepriced(Order, HeldUntil, attempt: 3))
            .Effects
            .ShouldContain(AuthoriseAttempt(SagaContracts.RepricedAuthorisation, 3));
    }

    [Fact]
    public void An_attempt_nobody_ended_in_time_is_a_timeout_and_its_verdict_stays_owed()
    {
        OrderFulfilment order = Ending();
        DateTimeOffset ends = Now + Delays.Payment;

        ShouldDo(
            Decide(order, new TimerRanOut(FulfilmentTimer.PaymentEnd, order.PaymentEndWaitEndsAt)),
            Compensating(order, CancelReasons.PaymentTimeout) with { PaymentWaitEndsAt = ends },
            ReleaseTheStock,
            ArmRelease,
            new ArmTimer(FulfilmentTimer.Payment, Delays.Payment, ends));
    }

    [Fact]
    public void A_proposal_moves_the_wait_to_its_own_end()
    {
        OrderFulfilment order = Pricing();
        DateTimeOffset expires = Now.AddMinutes(20);

        ShouldDo(
            Decide(order, SagaContracts.OrderPriceProposed(Order, expires)),
            order with { PriceWaitEndsAt = expires },
            new ArmTimer(FulfilmentTimer.Price, TimeSpan.FromMinutes(20), expires));
    }

    [Fact]
    public void A_proposal_for_another_attempt_or_after_the_wait_was_closed_moves_nothing()
    {
        OrderFulfilment closed = Pricing() with { PriceCheckPending = true };

        ShouldDo(Decide(Pricing(), SagaContracts.OrderPriceProposed(Order, Limit, attempt: 1)), Pricing());
        ShouldDo(Decide(closed, SagaContracts.OrderPriceProposed(Order, Limit)), closed);
    }

    [Fact]
    public void A_new_price_starts_the_next_attempt()
    {
        OrderFulfilment order = Pricing() with { PriceCheckPending = true };

        ShouldDo(
            Decide(order, SagaContracts.OrderRepriced(Order, HeldUntil)),
            Entered(order, FulfilmentStage.AwaitingPayment) with
            {
                Total = SagaContracts.RepricedTotal,
                AuthorisationAmount = SagaContracts.RepricedAuthorisation,
                PaymentAttempt = 2,
                PriceHeldUntil = HeldUntil,
                PriceCheckPending = false,
                PaymentVerdictOutstanding = true,
                PaymentWaitEndsAt = HeldUntil
            },
            new DisarmTimer(FulfilmentTimer.Price),
            AuthoriseAttempt(SagaContracts.RepricedAuthorisation, 2),
            new ArmTimer(FulfilmentTimer.Payment, TimeSpan.FromMinutes(30), HeldUntil));
    }

    [Fact]
    public void A_new_price_for_another_attempt_starts_none() =>
        ShouldDo(Decide(Pricing(), SagaContracts.OrderRepriced(Order, HeldUntil, attempt: 1)), Pricing());

    [Fact]
    public void A_new_price_after_an_observed_cancellation_starts_none_and_gives_the_stock_back()
    {
        OrderFulfilment order = Pricing() with { CancellationObserved = true };

        ShouldDo(
            Decide(order, SagaContracts.OrderRepriced(Order, HeldUntil)),
            Compensating(order, CancelReasons.PaymentTimeout),
            new DisarmTimer(FulfilmentTimer.Price),
            ReleaseTheStock,
            ArmRelease);
    }

    [Fact]
    public void A_price_nobody_answered_for_is_closed_by_the_order_within_one_more_wait()
    {
        OrderFulfilment order = Pricing();
        DateTimeOffset ends = Now + Delays.Payment;

        ShouldDo(
            Decide(order, new TimerRanOut(FulfilmentTimer.Price, Limit)),
            order with { PriceCheckPending = true, PriceWaitEndsAt = ends },
            new SendCommand(FulfilmentService.Ordering, new ExpirePriceWait(Order, 1)),
            new ArmTimer(FulfilmentTimer.Price, Delays.Payment, ends));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_price_wait_ends_unpaid_where_it_was_closed_or_a_cancellation_observed(bool closed, bool cancelled)
    {
        OrderFulfilment order = Pricing() with { PriceCheckPending = closed, CancellationObserved = cancelled };

        ShouldDo(
            Decide(order, new TimerRanOut(FulfilmentTimer.Price, Limit)),
            Compensating(order, CancelReasons.PaymentTimeout),
            ReleaseTheStock,
            ArmRelease);
    }

    [Fact]
    public void An_acknowledged_order_waits_for_its_despatch()
    {
        OrderFulfilment order = At(FulfilmentStage.AwaitingConfirmation);
        OrderFulfilment cancelled = order with { CancellationObserved = true };

        ShouldDo(
            Decide(order, All["OrderConfirmed"]),
            Entered(order, FulfilmentStage.Confirmed),
            new DisarmTimer(FulfilmentTimer.Confirmation),
            new ArmTimer(FulfilmentTimer.Despatch, Delays.Despatch));
        ShouldDo(
            Decide(cancelled, All["OrderConfirmed"]),
            Entered(cancelled, FulfilmentStage.Confirmed),
            new DisarmTimer(FulfilmentTimer.Confirmation),
            Review(ReviewReasons.CancelledAfterConfirmation),
            new ArmTimer(FulfilmentTimer.Despatch, Delays.Despatch));
    }

    [Theory]
    [InlineData("AwaitingConfirmation", FulfilmentTimer.Confirmation)]
    [InlineData("Confirmed", FulfilmentTimer.Despatch)]
    [Covers("AwaitingConfirmation", "ShipmentDispatched")]
    public void A_despatch_ships_the_order_and_ends(string stage, FulfilmentTimer waited)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage));
        OrderFulfilment cancelled = order with { CancellationObserved = true };

        ShouldDo(Decide(order, All["ShipmentDispatched"]), order, new DisarmTimer(waited), Shipped(), Done);
        ShouldDo(
            Decide(cancelled, All["ShipmentDispatched"]),
            cancelled,
            new DisarmTimer(waited),
            Shipped(),
            Review(ReviewReasons.CancelledAfterConfirmation),
            Done);
    }

    [Theory]
    [InlineData("AwaitingConfirmation", "ConfirmationTimeout.Received", ReviewReasons.NotConfirmed)]
    [InlineData("Confirmed", "DespatchTimeout.Received", ReviewReasons.NotDespatched)]
    public void A_paid_order_nobody_moves_on_is_a_review(string stage, string timeout, string reason)
    {
        OrderFulfilment order = At(Enum.Parse<FulfilmentStage>(stage));

        ShouldDo(Decide(order, All[timeout]), order, Review(reason), Done);
    }

    [Fact]
    public void A_cancellation_of_a_confirmed_order_is_a_review_and_releases_nothing()
    {
        OrderFulfilment order = At(FulfilmentStage.Confirmed);

        ShouldDo(
            Decide(order, All["OrderCancelled"]),
            order,
            new DisarmTimer(FulfilmentTimer.Despatch),
            Review(ReviewReasons.CancelledAfterConfirmation),
            Done);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_settled_release_cancels_the_order_and_ends_unless_a_verdict_is_owed(bool owed)
    {
        OrderFulfilment order = At(FulfilmentStage.Compensating) with { PaymentVerdictOutstanding = owed };
        OrderFulfilment settled = order with { StockReleaseSettled = true };
        FulfilmentEffect[] end = owed ? [] : [Done];

        ShouldDo(
            Decide(order, All["StockReleased"]),
            settled,
            [new DisarmTimer(FulfilmentTimer.Release), Cancel(CancelReasons.CustomerRequest), .. end]);
        ShouldDo(
            Decide(order, All["ReleaseTimeout.Received"]),
            settled,
            [Cancel(CancelReasons.CustomerRequest), Review(ReviewReasons.StockNotReleased), .. end]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Covers("Compensating", "PaymentTimeout.Received")]
    public void A_verdict_while_compensating_ends_it_once_the_stock_has_settled(bool settled)
    {
        OrderFulfilment order = At(FulfilmentStage.Compensating) with
        {
            PaymentVerdictOutstanding = true,
            StockReleaseSettled = settled
        };
        OrderFulfilment heard = order with { PaymentVerdictOutstanding = false };
        DisarmTimer disarm = new(FulfilmentTimer.Payment);
        FulfilmentEffect[] end = settled ? [Done] : [];

        ShouldDo(
            Decide(order, All["PaymentAuthorised"]),
            heard,
            [disarm, Review(ReviewReasons.PaymentAuthorisedDuringCompensation), .. end]);
        ShouldDo(Decide(order, All["PaymentDeclined"]), heard, [disarm, .. end]);
        ShouldDo(Decide(order, All["PaymentAttemptEnded"]), heard, [disarm, .. end]);
        ShouldDo(Decide(order, All["PaymentTimeout.Received"]), heard, end);
        ShouldDo(
            Decide(order with { PaymentWaitEndsAt = Now }, new TimerRanOut(FulfilmentTimer.Payment, Now)),
            heard with { PaymentWaitEndsAt = Now },
            end);
    }

    [Fact]
    [Covers("Compensating", "OrderConfirmed")]
    [Covers("Compensating", "ShipmentDispatched")]
    public void Word_of_the_order_while_compensating_is_passed_on_and_the_wait_goes_on()
    {
        OrderFulfilment order = At(FulfilmentStage.Compensating);

        ShouldDo(
            Decide(order, All["OrderConfirmed"]),
            order,
            Review(ReviewReasons.CancelledAfterConfirmation));
        ShouldDo(Decide(order, All["ShipmentDispatched"]), order, Shipped());
    }

    private static FulfilmentDecision Decide(OrderFulfilment order, object happened) =>
        new OrderFulfilmentDecisions(Delays).Decide(order, happened, Now);

    private static void ShouldDo(
        FulfilmentDecision decision,
        OrderFulfilment order,
        params FulfilmentEffect[] effects)
    {
        decision.Answer.ShouldBe(FulfilmentAnswer.Taken);
        decision.Order.ShouldBe(order);
        decision.Effects.ShouldBe(effects);
    }

    private static OrderFulfilment Entered(OrderFulfilment order, FulfilmentStage stage) =>
        order with { Stage = stage, StageEnteredAt = Now };

    private static OrderFulfilment Compensating(OrderFulfilment order, string reason) =>
        Entered(order, FulfilmentStage.Compensating) with { CancelReason = reason };

    /// <summary>An order whose payment is awaited while its price is held.</summary>
    private static OrderFulfilment Held() => At(FulfilmentStage.AwaitingPayment) with
    {
        PaymentVerdictOutstanding = true,
        PriceHeldUntil = HeldUntil,
        PriceLimit = Limit,
        PaymentWaitEndsAt = HeldUntil
    };

    private static OrderFulfilment Ending() => Held() with
    {
        Stage = FulfilmentStage.EndingPayment,
        PaymentEndWaitEndsAt = Now.AddMinutes(15)
    };

    private static OrderFulfilment Pricing() => Held() with
    {
        Stage = FulfilmentStage.AwaitingPrice,
        PaymentVerdictOutstanding = false,
        PriceWaitEndsAt = Limit
    };

    private static SendCommand Cancel(string reason) =>
        new(FulfilmentService.Ordering, new CancelOrder(Order, reason));

    private static SendCommand Review(string reason) =>
        new(FulfilmentService.Ordering, new FlagOrderForReview(Order, reason));

    private static SendCommand Shipped() =>
        new(FulfilmentService.Ordering, new MarkOrderShipped(Order, "TRACK-1"));

    private static SendCommand AuthoriseAttempt(decimal amount, int attempt) =>
        new(
            FulfilmentService.Payments,
            new AuthorisePayment(Order, amount, SagaContracts.Currency) { Attempt = attempt });
}
