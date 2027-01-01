// Removed with: Ordering
using System.Data;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using Dapper;
using Web.Bff.Persistence;
using Web.Bff.Privacy;

namespace Web.Bff.Orders;

/// <summary>ADR-051's order row, kept from its events by ranked columns, so arrival order never matters.</summary>
/// <remarks>Public, because §6.2's scan is public-only. Each statement inserts a missing row and fills only null
/// columns or replaces a lower-ranked fact (§10.7), so the inbox's later, separate commit is safe to repeat (§9.5).
/// </remarks>
public sealed class OrderProjection(
    IDbConnectionFactory connections,
    IErasedSubjects erased,
    TimeProvider clock,
    ILogger<OrderProjection> log)
    : IIntegrationEventHandler<OrderPlaced>,
      IIntegrationEventHandler<OrderConfirmed>,
      IIntegrationEventHandler<OrderAmended>,
      IIntegrationEventHandler<OrderPacked>,
      IIntegrationEventHandler<OrderAmendmentProposed>,
      IIntegrationEventHandler<OrderAmendmentAccepted>,
      IIntegrationEventHandler<OrderAmendmentClosed>,
      IIntegrationEventHandler<OrderPriceHoldExtended>,
      IIntegrationEventHandler<OrderPriceProposed>,
      IIntegrationEventHandler<OrderPriceProposalClosed>,
      IIntegrationEventHandler<OrderRepriced>,
      IIntegrationEventHandler<OrderCancelled>,
      IIntegrationEventHandler<PaymentAuthorised>,
      IIntegrationEventHandler<PaymentActionRequired>,
      IIntegrationEventHandler<PaymentCaptured>,
      IIntegrationEventHandler<PaymentRefunded>,
      IIntegrationEventHandler<ShipmentDispatched>,
      IIntegrationEventHandler<ShipmentDelivered>,
      IIntegrationEventHandler<ReceiptIssued>
{
    /// <summary>The event's lines, numbered by their position in it.</summary>
    private const string InsertLinesSql =
        """
        INSERT INTO bff.OrderLines (
            OrderId, LineNumber, LineId, ProductId, Unit, OrderedQuantity, Quantity, UnitPrice, DiscountAmount,
            TaxAmount, TaxRate)
        SELECT @OrderId, l.LineNumber, l.LineId, l.ProductId, l.Unit, l.OrderedQuantity, l.Quantity, l.UnitPrice,
            l.DiscountAmount, l.TaxAmount, l.TaxRate
        FROM OPENJSON(@Lines)
            WITH (
                LineNumber int '$.LineNumber',
                LineId uniqueidentifier '$.LineId',
                ProductId uniqueidentifier '$.ProductId',
                Unit nvarchar(3) '$.Unit',
                OrderedQuantity decimal(19, 3) '$.OrderedQuantity',
                Quantity decimal(19, 3) '$.Quantity',
                UnitPrice decimal(38, 10) '$.UnitPrice',
                DiscountAmount decimal(38, 10) '$.DiscountAmount',
                TaxAmount decimal(38, 10) '$.TaxAmount',
                TaxRate decimal(38, 10) '$.TaxRate') AS l;
        """;

    /// <summary>ADR-416: the last re-pricing's prices, on the lines of an order no amendment has replaced.</summary>
    private const string RepriceLinesSql =
        """
        UPDATE l
        SET
            UnitPrice      = r.UnitPrice,
            DiscountAmount = r.DiscountAmount,
            TaxAmount      = r.TaxAmount
        FROM bff.OrderLines l
        INNER JOIN bff.Orders o
            ON o.OrderId = l.OrderId
            AND o.Revision IS NULL
        CROSS APPLY OPENJSON(o.Repricing, '$.Lines')
            WITH (
                LineId uniqueidentifier '$.LineId',
                UnitPrice decimal(38, 10) '$.UnitPrice',
                DiscountAmount decimal(38, 10) '$.DiscountAmount',
                TaxAmount decimal(38, 10) '$.TaxAmount') AS r
        WHERE l.OrderId = @OrderId
            AND l.LineId = r.LineId;
        """;

    /// <summary>A placement's or a confirmation's lines, inserted only where none are held yet.</summary>
    private const string LinesSql =
        $"""
        -- UPDLOCK makes the line-carrying events for one order wait for each other.
        IF NOT EXISTS (SELECT 1 FROM bff.OrderLines WITH (UPDLOCK, HOLDLOCK) WHERE OrderId = @OrderId)
        BEGIN
            {InsertLinesSql}

            {RepriceLinesSql}
        END;
        """;

    /// <summary>A confirmation's parts go with its total. A re-pricing that came first wrote a total and kept no parts,
    /// so there they still land, and the read lays its amounts over them (ADR-416).</summary>
    private const string BreakdownSql =
        """
        CASE
                    WHEN target.TotalAmount IS NULL THEN @Breakdown
                    WHEN target.Repricing IS NOT NULL AND target.Revision IS NULL
                        THEN COALESCE(target.Breakdown, @Breakdown)
                    ELSE target.Breakdown
                END
        """;

    /// <summary>ADR-416: a placement's parts replace a confirmation's, which may be a later price's, and never an
    /// amendment's.</summary>
    private const string PlacedBreakdownSql =
        "CASE WHEN target.Revision IS NULL THEN COALESCE(@Breakdown, target.Breakdown) ELSE target.Breakdown END";

    /// <summary>The later of the two deadlines, since each event that carries one may arrive last.</summary>
    private const string LatestHoldSql =
        """
        CASE
                    WHEN @PriceHeldUntil IS NULL OR target.PriceHeldUntil > @PriceHeldUntil THEN target.PriceHeldUntil
                    ELSE @PriceHeldUntil
                END
        """;

    /// <summary>The row's side of <see cref="OrderView"/>'s rule for what an unpaid order alone shows, so that a write
    /// the read would hide leaves <c>AsOf</c> (ADR-261).</summary>
    private const string UnpaidSql =
        "COALESCE(o.AuthorisedAt, o.ConfirmedAt, o.DispatchedAt, o.DeliveredAt, o.CancelledAt) IS NULL";

    /// <summary>The owner as the row now holds it, read after the commit for the mismatch check.</summary>
    private const string OwnerSql =
        """
        SELECT CustomerId
        FROM bff.Orders
        WHERE OrderId = @OrderId;
        """;

    /// <summary>
    /// The row just written for an erased subject, which the lines follow by the foreign key's cascade, and the
    /// order's id kept apart for the events that name no customer (ADR-098).
    /// </summary>
    private const string DeleteErasedSql =
        """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        INSERT INTO bff.ErasedOrders (OrderId, ErasedAt)
        SELECT o.OrderId, @Now
        FROM bff.Orders AS o
        WHERE o.OrderId = @OrderId
            AND o.CustomerId = @CustomerId
            AND NOT EXISTS (SELECT 1 FROM bff.ErasedOrders AS e WHERE e.OrderId = o.OrderId);

        DELETE FROM bff.Orders
        WHERE OrderId = @OrderId
            AND CustomerId = @CustomerId;

        COMMIT;
        """;

    /// <summary>
    /// An event published after Ordering anonymised its order carries the empty id: the order is erased here as well,
    /// whoever the row still names, and its id is kept (E.6.9, ADR-098).
    /// </summary>
    private const string DeleteAnonymisedSql =
        """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        INSERT INTO bff.ErasedOrders (OrderId, ErasedAt)
        SELECT @OrderId, @Now
        WHERE NOT EXISTS (
            SELECT 1 FROM bff.ErasedOrders WITH (UPDLOCK, HOLDLOCK)
            WHERE OrderId = @OrderId);

        DELETE FROM bff.Orders
        WHERE OrderId = @OrderId;

        COMMIT;
        """;

    /// <summary>
    /// Run after a write that names no customer: an order already erased is not given an ownerless row, whichever
    /// of the erasure and the event came first (ADR-098).
    /// </summary>
    private const string DeleteOwnerlessErasedSql =
        """
        IF EXISTS (SELECT 1 FROM bff.ErasedOrders WHERE OrderId = @OrderId)
            DELETE FROM bff.Orders
            WHERE OrderId = @OrderId
                AND CustomerId IS NULL;
        """;

    private const string PlacedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (
                OrderId, CustomerId, ErasedUnder, Currency, TotalAmount, Breakdown, AuthorisationAmount,
                PriceHeldUntil, PlacedAt, FirstSeenAt, AsOf)
            VALUES (
                @OrderId, @CustomerId, @ErasedUnder, @Currency, @TotalAmount, @Breakdown, @AuthorisationAmount,
                @PriceHeldUntil, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND target.PlacedAt IS NULL THEN
            UPDATE SET
                ErasedUnder         =
                    CASE WHEN target.CustomerId IS NULL THEN @ErasedUnder ELSE target.ErasedUnder END,
                CustomerId          = COALESCE(target.CustomerId, @CustomerId),
                Currency            = COALESCE(target.Currency, @Currency),
                TotalAmount         = COALESCE(target.TotalAmount, @TotalAmount),
                Breakdown           =
                    {PlacedBreakdownSql},
                AuthorisationAmount =
                    CASE WHEN target.PricedAttempt > 1 THEN target.AuthorisationAmount ELSE @AuthorisationAmount END,
                PriceHeldUntil      = {LatestHoldSql},
                PlacedAt            = @OccurredAt,
                AsOf                = @Now;

        {LinesSql}

        COMMIT;

        {OwnerSql}
        """;

    private const string ConfirmedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (
                OrderId, CustomerId, ErasedUnder, Currency, TotalAmount, Breakdown, ConfirmedAt, FirstSeenAt, AsOf)
            VALUES (
                @OrderId, @CustomerId, @ErasedUnder, @Currency, @TotalAmount, @Breakdown, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND target.ConfirmedAt IS NULL THEN
            UPDATE SET
                ErasedUnder = CASE WHEN target.CustomerId IS NULL THEN @ErasedUnder ELSE target.ErasedUnder END,
                CustomerId  = COALESCE(target.CustomerId, @CustomerId),
                Currency    = COALESCE(target.Currency, @Currency),
                TotalAmount = COALESCE(target.TotalAmount, @TotalAmount),
                Breakdown   = {BreakdownSql},
                ConfirmedAt = @OccurredAt,
                AsOf        = @Now;

        {LinesSql}

        COMMIT;

        {OwnerSql}
        """;

    /// <summary>ADR-324: an amendment's total and lines, replacing those of a lower revision or of none.</summary>
    private const string AmendedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, Currency, TotalAmount, Breakdown, Revision, FirstSeenAt, AsOf)
            VALUES (@OrderId, @Currency, @TotalAmount, @Breakdown, @Revision, @Now, @Now)
        WHEN MATCHED AND (target.Revision IS NULL OR target.Revision < @Revision) THEN
            -- The currency goes with the total: CK_Orders_Total holds the pair together.
            UPDATE SET
                Currency    = @Currency,
                TotalAmount = @TotalAmount,
                Breakdown   = @Breakdown,
                Revision    = @Revision,
                AsOf        = @Now;

        -- Only a revision the row has not reached replaces the lines; a placement after it finds them and adds none.
        IF @@ROWCOUNT > 0
        BEGIN
            DELETE FROM bff.OrderLines
            WHERE OrderId = @OrderId;

            {InsertLinesSql}
        END;

        -- Whatever the revision: a later amendment that arrived first says nothing of this one's payment (ADR-379).
        UPDATE bff.Orders
        SET
            AppliedSupplement = @SupplementSequence,
            AsOf              = @Now
        WHERE OrderId = @OrderId
            AND @SupplementSequence > COALESCE(AppliedSupplement, 0);

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-329: the instant alone, since the total and the lines are the amendments' to move.</summary>
    private const string PackedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, PackedAt, FirstSeenAt, AsOf)
            VALUES (@OrderId, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND target.PackedAt IS NULL THEN
            UPDATE SET
                PackedAt = @OccurredAt,
                AsOf     = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>The order's row, given to a proposal's event that arrives before any other of it.</summary>
    private const string OrderRowSql =
        """
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, FirstSeenAt, AsOf)
            VALUES (@OrderId, @Now, @Now);
        """;

    /// <summary>ADR-335: what was proposed, once. An end already held leaves <c>AsOf</c>, as ADR-261 has it.</summary>
    private const string ProposedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        {OrderRowSql}

        MERGE bff.OrderProposals WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId, ProposalId = @ProposalId) AS source
            ON target.OrderId = source.OrderId
            AND target.ProposalId = source.ProposalId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, ProposalId, Currency, TotalAmount, Lines, ProposedAt, ExpiresAt)
            VALUES (@OrderId, @ProposalId, @Currency, @TotalAmount, @Lines, @OccurredAt, @ExpiresAt)
        WHEN MATCHED AND target.ProposedAt IS NULL THEN
            UPDATE SET
                Currency    = @Currency,
                TotalAmount = @TotalAmount,
                Lines       = @Lines,
                ProposedAt  = @OccurredAt,
                ExpiresAt   = @ExpiresAt;

        IF @@ROWCOUNT > 0
            UPDATE o
            SET AsOf = @Now
            FROM bff.Orders o
            INNER JOIN bff.OrderProposals p
                ON p.OrderId = o.OrderId
                AND p.ProposalId = @ProposalId
            WHERE o.OrderId = @OrderId
                AND p.ClosedAt IS NULL;

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-379: that a proposal was accepted and waits for its payment, beside what was proposed.</summary>
    private const string PaymentAwaitedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        {OrderRowSql}

        MERGE bff.OrderProposals WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId, ProposalId = @ProposalId) AS source
            ON target.OrderId = source.OrderId
            AND target.ProposalId = source.ProposalId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, ProposalId, SupplementAmount, SupplementSequence, PaymentExpiresAt)
            VALUES (@OrderId, @ProposalId, @SupplementAmount, @SupplementSequence, @PaymentExpiresAt)
        WHEN MATCHED AND target.SupplementSequence IS NULL THEN
            UPDATE SET
                SupplementAmount   = @SupplementAmount,
                SupplementSequence = @SupplementSequence,
                PaymentExpiresAt   = @PaymentExpiresAt;

        IF @@ROWCOUNT > 0
            UPDATE o
            SET AsOf = @Now
            FROM bff.Orders o
            INNER JOIN bff.OrderProposals p
                ON p.OrderId = o.OrderId
                AND p.ProposalId = @ProposalId
            WHERE o.OrderId = @OrderId
                AND p.ProposedAt IS NOT NULL
                AND p.ClosedAt IS NULL;

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-335: that a proposal ended, whichever way; the order's own events carry what it changed.</summary>
    private const string ProposalClosedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        {OrderRowSql}

        MERGE bff.OrderProposals WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId, ProposalId = @ProposalId) AS source
            ON target.OrderId = source.OrderId
            AND target.ProposalId = source.ProposalId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, ProposalId, ClosedAt)
            VALUES (@OrderId, @ProposalId, @OccurredAt)
        WHEN MATCHED AND target.ClosedAt IS NULL THEN
            UPDATE SET ClosedAt = @OccurredAt;

        IF @@ROWCOUNT > 0
            UPDATE o
            SET AsOf = @Now
            FROM bff.Orders o
            INNER JOIN bff.OrderProposals p
                ON p.OrderId = o.OrderId
                AND p.ProposalId = @ProposalId
            WHERE o.OrderId = @OrderId
                AND p.ProposedAt IS NOT NULL;

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-416: a hold that goes on, which moves nothing but its deadline.</summary>
    private const string HoldExtendedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS o
        USING (SELECT OrderId = @OrderId) AS source
            ON o.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, PriceHeldUntil, FirstSeenAt, AsOf)
            VALUES (@OrderId, @PriceHeldUntil, @Now, @Now)
        WHEN MATCHED AND (o.PriceHeldUntil IS NULL OR o.PriceHeldUntil < @PriceHeldUntil) THEN
            UPDATE SET
                PriceHeldUntil = @PriceHeldUntil,
                AsOf           = CASE WHEN {UnpaidSql} THEN @Now ELSE o.AsOf END;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-416: a higher attempt's prices. An amendment's total and lines stand over them, whichever came
    /// first; the most to be charged does not, since no amendment says it (ADR-315).</summary>
    private const string RepricedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (
                OrderId, Currency, TotalAmount, AuthorisationAmount, PriceHeldUntil, PricedAttempt, Repricing,
                FirstSeenAt, AsOf)
            VALUES (
                @OrderId, @Currency, @TotalAmount, @AuthorisationAmount, @PriceHeldUntil, @Attempt, @Repricing,
                @Now, @Now)
        WHEN MATCHED AND target.PricedAttempt < @Attempt THEN
            -- The action of an attempt before this one pays a price the order no longer has.
            UPDATE SET
                Currency               = CASE WHEN target.Revision IS NULL THEN @Currency ELSE target.Currency END,
                TotalAmount            =
                    CASE WHEN target.Revision IS NULL THEN @TotalAmount ELSE target.TotalAmount END,
                AuthorisationAmount    = @AuthorisationAmount,
                PriceHeldUntil         = {LatestHoldSql},
                PricedAttempt          = @Attempt,
                Repricing              = @Repricing,
                PaymentActionKind      =
                    CASE WHEN COALESCE(target.PaymentActionAttempt, 1) >= @Attempt THEN target.PaymentActionKind END,
                PaymentActionExpiresAt =
                    CASE
                        WHEN COALESCE(target.PaymentActionAttempt, 1) >= @Attempt THEN target.PaymentActionExpiresAt
                    END,
                PaymentActionAttempt   =
                    CASE WHEN target.PaymentActionAttempt >= @Attempt THEN target.PaymentActionAttempt END,
                AsOf                   = @Now;

        IF @@ROWCOUNT > 0
        BEGIN
            {RepriceLinesSql}
        END;

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-416: what was proposed, once. <c>AsOf</c> moves only where the read shows it as open.</summary>
    private const string PriceProposedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        {OrderRowSql}

        MERGE bff.OrderPriceProposals WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId, ProposalId = @ProposalId) AS source
            ON target.OrderId = source.OrderId
            AND target.ProposalId = source.ProposalId
        WHEN NOT MATCHED THEN
            INSERT (
                OrderId, ProposalId, Attempt, Currency, HeldTotalAmount, TotalAmount, HeldAuthorisationAmount,
                AuthorisationAmount, Lines, ProposedAt, ExpiresAt)
            VALUES (
                @OrderId, @ProposalId, @Attempt, @Currency, @HeldTotalAmount, @TotalAmount, @HeldAuthorisationAmount,
                @AuthorisationAmount, @Lines, @OccurredAt, @ExpiresAt)
        WHEN MATCHED AND target.ProposedAt IS NULL THEN
            UPDATE SET
                Attempt                 = @Attempt,
                Currency                = @Currency,
                HeldTotalAmount         = @HeldTotalAmount,
                TotalAmount             = @TotalAmount,
                HeldAuthorisationAmount = @HeldAuthorisationAmount,
                AuthorisationAmount     = @AuthorisationAmount,
                Lines                   = @Lines,
                ProposedAt              = @OccurredAt,
                ExpiresAt               = @ExpiresAt;

        IF @@ROWCOUNT > 0
            UPDATE o
            SET AsOf = @Now
            FROM bff.Orders o
            INNER JOIN bff.OrderPriceProposals p
                ON p.OrderId = o.OrderId
                AND p.ProposalId = @ProposalId
            WHERE o.OrderId = @OrderId
                AND p.ClosedAt IS NULL
                AND p.Attempt > o.PricedAttempt
                AND {UnpaidSql};

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-416: that a price proposal ended. Its re-pricing may have ended it already, and moved
    /// <c>AsOf</c> as it did.</summary>
    private const string PriceProposalClosedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        {OrderRowSql}

        MERGE bff.OrderPriceProposals WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId, ProposalId = @ProposalId) AS source
            ON target.OrderId = source.OrderId
            AND target.ProposalId = source.ProposalId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, ProposalId, ClosedAt, Outcome)
            VALUES (@OrderId, @ProposalId, @OccurredAt, @Outcome)
        WHEN MATCHED AND target.ClosedAt IS NULL THEN
            UPDATE SET
                ClosedAt = @OccurredAt,
                Outcome  = @Outcome;

        IF @@ROWCOUNT > 0
            UPDATE o
            SET AsOf = @Now
            FROM bff.Orders o
            INNER JOIN bff.OrderPriceProposals p
                ON p.OrderId = o.OrderId
                AND p.ProposalId = @ProposalId
            WHERE o.OrderId = @OrderId
                AND p.Attempt > o.PricedAttempt
                AND {UnpaidSql};

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    private const string CancelledSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, CustomerId, ErasedUnder, CancelledAt, CancelOutcome, FirstSeenAt, AsOf)
            VALUES (@OrderId, @CustomerId, @ErasedUnder, @OccurredAt, @CancelOutcome, @Now, @Now)
        WHEN MATCHED AND target.CancelledAt IS NULL THEN
            UPDATE SET
                ErasedUnder   = CASE WHEN target.CustomerId IS NULL THEN @ErasedUnder ELSE target.ErasedUnder END,
                CustomerId    = COALESCE(target.CustomerId, @CustomerId),
                CancelledAt   = @OccurredAt,
                CancelOutcome = @CancelOutcome,
                AsOf          = @Now;

        {OwnerSql}
        """;

    private const string AuthorisedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, PaymentCurrency, AuthorisedAt, AuthorisedAmount, FirstSeenAt, AsOf)
            VALUES (@OrderId, @PaymentCurrency, @OccurredAt, @Amount, @Now, @Now)
        WHEN MATCHED AND target.AuthorisedAt IS NULL THEN
            UPDATE SET
                PaymentCurrency  = COALESCE(target.PaymentCurrency, @PaymentCurrency),
                AuthorisedAt     = @OccurredAt,
                AuthorisedAmount = @Amount,
                AsOf             = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>The one action an attempt asks for, over an earlier attempt's and never over a later one's or a later
    /// price (ADR-416).</summary>
    /// <remarks>An action with no attempt beside it is the version before's, which knew only the first (ADR-248).
    /// </remarks>
    private const string ActionRequiredSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, PaymentActionKind, PaymentActionExpiresAt, PaymentActionAttempt, FirstSeenAt, AsOf)
            VALUES (@OrderId, @Kind, @ExpiresAt, @Attempt, @Now, @Now)
        WHEN MATCHED
            AND @Attempt >= target.PricedAttempt
            AND (target.PaymentActionKind IS NULL OR COALESCE(target.PaymentActionAttempt, 1) < @Attempt) THEN
            UPDATE SET
                PaymentActionKind      = @Kind,
                PaymentActionExpiresAt = @ExpiresAt,
                PaymentActionAttempt   = @Attempt,
                AsOf                   = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>What was taken and when, kept for a later read; no response returns it yet (ADR-257).</summary>
    /// <remarks>ADR-261: so <c>AsOf</c> moves only where the capture gives the payment its currency.</remarks>
    private const string CapturedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, PaymentCurrency, CapturedAt, CapturedAmount, FirstSeenAt, AsOf)
            VALUES (@OrderId, @PaymentCurrency, @OccurredAt, @Amount, @Now, @Now)
        WHEN MATCHED AND target.CapturedAt IS NULL THEN
            UPDATE SET
                PaymentCurrency = COALESCE(target.PaymentCurrency, @PaymentCurrency),
                CapturedAt      = @OccurredAt,
                CapturedAmount  = @Amount,
                AsOf            = CASE WHEN target.PaymentCurrency IS NULL THEN @Now ELSE target.AsOf END;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-258: each refund is kept once under its id, and the order's amount is their sum.</summary>
    private const string RefundedSql =
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, FirstSeenAt, AsOf)
            VALUES (@OrderId, @Now, @Now);

        -- A refund the version before wrote has no row yet, so it is kept under its order's id before the sum.
        -- UPDLOCK makes two refunds of one order wait for each other.
        INSERT INTO bff.OrderRefunds (OrderId, RefundId, Amount, RefundedAt)
        SELECT o.OrderId, o.OrderId, o.RefundedAmount, o.RefundedAt
        FROM bff.Orders o WITH (UPDLOCK, HOLDLOCK)
        WHERE o.OrderId = @OrderId
            AND o.RefundedAt IS NOT NULL
            AND NOT EXISTS (SELECT 1 FROM bff.OrderRefunds r WHERE r.OrderId = o.OrderId);

        INSERT INTO bff.OrderRefunds (OrderId, RefundId, Amount, RefundedAt)
        SELECT @OrderId, @RefundId, @Amount, @OccurredAt
        WHERE NOT EXISTS (
            SELECT 1
            FROM bff.OrderRefunds WITH (UPDLOCK, HOLDLOCK)
            WHERE OrderId = @OrderId
                AND RefundId = @RefundId);

        -- Only a refund not seen before writes the order, so a second copy leaves AsOf as it was.
        IF @@ROWCOUNT > 0
            UPDATE bff.Orders
            SET
                PaymentCurrency = COALESCE(PaymentCurrency, @PaymentCurrency),
                RefundedAt      = (SELECT MIN(r.RefundedAt) FROM bff.OrderRefunds r WHERE r.OrderId = @OrderId),
                RefundedAmount  = (SELECT SUM(r.Amount) FROM bff.OrderRefunds r WHERE r.OrderId = @OrderId),
                AsOf            = @Now
            WHERE OrderId = @OrderId;

        COMMIT;

        {DeleteOwnerlessErasedSql}
        """;

    private const string DispatchedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, TrackingNumber, DispatchedAt, FirstSeenAt, AsOf)
            VALUES (@OrderId, @TrackingNumber, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND target.DispatchedAt IS NULL THEN
            UPDATE SET
                TrackingNumber = COALESCE(target.TrackingNumber, @TrackingNumber),
                DispatchedAt   = @OccurredAt,
                AsOf           = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    private const string DeliveredSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, TrackingNumber, DeliveredAt, FirstSeenAt, AsOf)
            VALUES (@OrderId, @TrackingNumber, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND target.DeliveredAt IS NULL THEN
            UPDATE SET
                TrackingNumber = COALESCE(target.TrackingNumber, @TrackingNumber),
                DeliveredAt    = @OccurredAt,
                AsOf           = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    /// <summary>ADR-366: the newest receipt's instant, so a later one tells a watching buyer to read again.</summary>
    private const string ReceiptIssuedSql =
        $"""
        MERGE bff.Orders WITH (HOLDLOCK) AS target
        USING (SELECT OrderId = @OrderId) AS source
            ON target.OrderId = source.OrderId
        WHEN NOT MATCHED THEN
            INSERT (OrderId, ReceiptIssuedAt, FirstSeenAt, AsOf)
            VALUES (@OrderId, @OccurredAt, @Now, @Now)
        WHEN MATCHED AND (target.ReceiptIssuedAt IS NULL OR target.ReceiptIssuedAt < @OccurredAt) THEN
            UPDATE SET
                ReceiptIssuedAt = @OccurredAt,
                AsOf            = @Now;

        {DeleteOwnerlessErasedSql}
        """;

    // CA1848 (ADR-019). Ids only, as §13.4 allows.
    private static readonly Action<ILogger, Guid, Guid?, Guid, Exception?> CustomerMismatch =
        LoggerMessage.Define<Guid, Guid?, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(CustomerMismatch)),
            "Order {OrderId} keeps customer {KeptCustomerId}; an Ordering event named {EventCustomerId}.");

    private static readonly Action<ILogger, string, Guid, int, Exception?> ValueDropped =
        LoggerMessage.Define<string, Guid, int>(
            LogLevel.Warning,
            new EventId(2, nameof(ValueDropped)),
            "Dropped {Field} on order {OrderId}: blank, longer than its column's {Width} characters, or outside its " +
            "alphabet.");

    public Task HandleAsync(OrderPlaced integrationEvent, CancellationToken ct) =>
        LinedAsync(
            PlacedSql,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            integrationEvent.AuthorisationAmount,
            integrationEvent.Currency,
            BreakdownJson(
                integrationEvent.TotalAmount,
                integrationEvent.SubtotalAmount,
                integrationEvent.DiscountAmount,
                integrationEvent.ChargesAmount,
                integrationEvent.TaxAmount,
                integrationEvent.PricesIncludeTax,
                integrationEvent.Charges?.Select(ChargeOf)),
            integrationEvent.Lines.Select(LineOf),
            nameof(OrderPlaced),
            integrationEvent.ErasedUnder,
            integrationEvent.OccurredAt,
            ct,
            integrationEvent.PriceHeldUntil);

    public Task HandleAsync(OrderConfirmed integrationEvent, CancellationToken ct) =>
        LinedAsync(
            ConfirmedSql,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            authorisationAmount: null,
            integrationEvent.Currency,
            BreakdownJson(
                integrationEvent.TotalAmount,
                integrationEvent.SubtotalAmount,
                integrationEvent.DiscountAmount,
                integrationEvent.ChargesAmount,
                integrationEvent.TaxAmount,
                integrationEvent.PricesIncludeTax,
                integrationEvent.Charges?.Select(ChargeOf)),
            integrationEvent.Lines.Select(LineOf),
            nameof(OrderConfirmed),
            integrationEvent.ErasedUnder,
            integrationEvent.OccurredAt,
            ct);

    public Task HandleAsync(OrderAmended integrationEvent, CancellationToken ct)
    {
        // As PaymentAsync refuses it: a total whose currency cannot be stored is a number nobody can render.
        if (CurrencyOf(integrationEvent.Currency, integrationEvent.OrderId) is not { } currency)
            return Task.CompletedTask;

        return WriteAsync(
            AmendedSql,
            new
            {
                integrationEvent.OrderId,
                Currency = currency,
                integrationEvent.TotalAmount,
                Breakdown = BreakdownJson(
                    integrationEvent.TotalAmount,
                    integrationEvent.SubtotalAmount,
                    integrationEvent.DiscountAmount,
                    integrationEvent.ChargesAmount,
                    integrationEvent.TaxAmount,
                    integrationEvent.PricesIncludeTax,
                    integrationEvent.Charges?.Select(ChargeOf),
                    integrationEvent.Revision),
                integrationEvent.Revision,
                integrationEvent.SupplementSequence,
                Now = clock.GetUtcNow(),
                Lines = LinesJson(
                    integrationEvent.Lines.Select(LineOf),
                    nameof(OrderAmended),
                    integrationEvent.OrderId)
            },
            ct);
    }

    public Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct) =>
        WriteAsync(
            PackedSql,
            new { integrationEvent.OrderId, integrationEvent.OccurredAt, Now = clock.GetUtcNow() },
            ct);

    public Task HandleAsync(OrderAmendmentProposed integrationEvent, CancellationToken ct)
    {
        // As an amendment's: a total whose currency cannot be stored is a number nobody can render.
        if (CurrencyOf(integrationEvent.Currency, integrationEvent.OrderId) is not { } currency)
            return Task.CompletedTask;

        return WriteAsync(
            ProposedSql,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.ProposalId,
                Currency = currency,
                integrationEvent.TotalAmount,
                integrationEvent.OccurredAt,
                integrationEvent.ExpiresAt,
                Now = clock.GetUtcNow(),
                Lines = ChangesJson(integrationEvent)
            },
            ct);
    }

    public Task HandleAsync(OrderAmendmentAccepted integrationEvent, CancellationToken ct) =>
        integrationEvent.SupplementSequence is null
            ? ProposalClosedAsync(
                integrationEvent.OrderId,
                integrationEvent.ProposalId,
                integrationEvent.OccurredAt,
                ct)
            : WriteAsync(
                PaymentAwaitedSql,
                new
                {
                    integrationEvent.OrderId,
                    integrationEvent.ProposalId,
                    integrationEvent.SupplementAmount,
                    integrationEvent.SupplementSequence,
                    PaymentExpiresAt = integrationEvent.SupplementExpiresAt,
                    Now = clock.GetUtcNow()
                },
                ct);

    public Task HandleAsync(OrderAmendmentClosed integrationEvent, CancellationToken ct) =>
        ProposalClosedAsync(
            integrationEvent.OrderId,
            integrationEvent.ProposalId,
            integrationEvent.OccurredAt,
            ct);

    public Task HandleAsync(OrderPriceHoldExtended integrationEvent, CancellationToken ct) =>
        WriteAsync(
            HoldExtendedSql,
            new { integrationEvent.OrderId, integrationEvent.PriceHeldUntil, Now = clock.GetUtcNow() },
            ct);

    public Task HandleAsync(OrderRepriced integrationEvent, CancellationToken ct)
    {
        // As an amendment's: a total whose currency cannot be stored is a number nobody can render.
        if (CurrencyOf(integrationEvent.Currency, integrationEvent.OrderId) is not { } currency)
            return Task.CompletedTask;

        return WriteAsync(
            RepricedSql,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.Attempt,
                Currency = currency,
                integrationEvent.TotalAmount,
                integrationEvent.AuthorisationAmount,
                integrationEvent.PriceHeldUntil,
                Repricing = JsonSerializer.Serialize(
                    new StoredRepricing(
                        integrationEvent.SubtotalAmount,
                        integrationEvent.DiscountAmount,
                        integrationEvent.ChargesAmount,
                        integrationEvent.TaxAmount,
                        [
                            .. integrationEvent.Lines.Select(l =>
                                new StoredRepricedLine(l.LineId, l.UnitPrice, l.DiscountAmount, l.TaxAmount))
                        ])),
                Now = clock.GetUtcNow()
            },
            ct);
    }

    public Task HandleAsync(OrderPriceProposed integrationEvent, CancellationToken ct)
    {
        // As an amendment's: a total whose currency cannot be stored is a number nobody can render.
        if (CurrencyOf(integrationEvent.Currency, integrationEvent.OrderId) is not { } currency)
            return Task.CompletedTask;

        return WriteAsync(
            PriceProposedSql,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.ProposalId,
                integrationEvent.Attempt,
                Currency = currency,
                integrationEvent.HeldTotalAmount,
                integrationEvent.TotalAmount,
                integrationEvent.HeldAuthorisationAmount,
                integrationEvent.AuthorisationAmount,
                Lines = JsonSerializer.Serialize(
                    integrationEvent.Lines.Select(l =>
                        new StoredProposedPrice(l.LineId, l.ProductId, l.HeldUnitPrice, l.UnitPrice))),
                integrationEvent.OccurredAt,
                integrationEvent.ExpiresAt,
                Now = clock.GetUtcNow()
            },
            ct);
    }

    public Task HandleAsync(OrderPriceProposalClosed integrationEvent, CancellationToken ct) =>
        WriteAsync(
            PriceProposalClosedSql,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.ProposalId,
                integrationEvent.OccurredAt,
                Outcome = Fitting(
                    integrationEvent.Outcome,
                    ProjectionLimits.PriceOutcomeMaxLength,
                    "Outcome",
                    integrationEvent.OrderId),
                Now = clock.GetUtcNow()
            },
            ct);

    public Task HandleAsync(OrderCancelled integrationEvent, CancellationToken ct) =>
        AttributeAsync(
            CancelledSql,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.ErasedUnder,
            integrationEvent.OccurredAt,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.CustomerId,
                ErasedUnder = ErasedUnderJson(integrationEvent.ErasedUnder),
                integrationEvent.OccurredAt,
                CancelOutcome = CancellationOutcome.Of(integrationEvent.Origin, integrationEvent.Reason),
                Now = clock.GetUtcNow()
            },
            ct);

    public Task HandleAsync(PaymentAuthorised integrationEvent, CancellationToken ct) =>
        // ADR-271: nothing is held for a payment due on delivery, so the buyer is shown no authorised amount.
        integrationEvent.OnDelivery
            ? Task.CompletedTask
            : PaymentAsync(
                AuthorisedSql,
                integrationEvent.OrderId,
                integrationEvent.Currency,
                integrationEvent.Amount,
                integrationEvent.OccurredAt,
                ct);

    public Task HandleAsync(PaymentActionRequired integrationEvent, CancellationToken ct)
    {
        // The columns are the first payment's; a supplement's action is read from Payments by its sequence (ADR-379).
        if (integrationEvent.Sequence is not null)
            return Task.CompletedTask;

        // A kind no client knows how to act on is dropped like a value that cannot fit; the schema refuses it too.
        if (!PaymentActionKinds.IsKnown(integrationEvent.Kind))
        {
            ValueDropped(
                log,
                "PaymentActionKind",
                integrationEvent.OrderId,
                ProjectionLimits.PaymentActionKindMaxLength,
                null);
            return Task.CompletedTask;
        }

        return WriteAsync(
            ActionRequiredSql,
            new
            {
                integrationEvent.OrderId,
                integrationEvent.Kind,
                integrationEvent.ExpiresAt,
                Attempt = integrationEvent.Attempt ?? 1,
                Now = clock.GetUtcNow()
            },
            ct);
    }

    public Task HandleAsync(PaymentCaptured integrationEvent, CancellationToken ct)
    {
        // A supplement's capture has a sequence and is not the order's amount, which the first capture alone writes.
        if (integrationEvent.Sequence is not null)
            return Task.CompletedTask;

        return PaymentAsync(
            CapturedSql,
            integrationEvent.OrderId,
            integrationEvent.Currency,
            integrationEvent.Amount,
            integrationEvent.OccurredAt,
            ct);
    }

    public Task HandleAsync(PaymentRefunded integrationEvent, CancellationToken ct)
    {
        // Money of an attempt that was replaced: the order's own payment is another, and nothing of it went back.
        if (integrationEvent.EndedAttempt is not null)
            return Task.CompletedTask;

        // As PaymentAsync refuses it: an amount whose currency cannot be stored is a number nobody can render.
        if (CurrencyOf(integrationEvent.Currency, integrationEvent.OrderId) is not { } currency)
            return Task.CompletedTask;

        return WriteAsync(
            RefundedSql,
            new
            {
                integrationEvent.OrderId,

                // ADR-258: a message of the version before names no refund, and an order had one.
                RefundId = integrationEvent.RefundId ?? integrationEvent.OrderId,
                PaymentCurrency = currency,
                integrationEvent.OccurredAt,
                integrationEvent.Amount,
                Now = clock.GetUtcNow()
            },
            ct);
    }

    public Task HandleAsync(ShipmentDispatched integrationEvent, CancellationToken ct) =>
        WriteAsync(
            DispatchedSql,
            new
            {
                integrationEvent.OrderId,
                TrackingNumber = TrackingOf(integrationEvent.TrackingNumber, integrationEvent.OrderId),
                integrationEvent.OccurredAt,
                Now = clock.GetUtcNow()
            },
            ct);

    public Task HandleAsync(ShipmentDelivered integrationEvent, CancellationToken ct) =>
        WriteAsync(
            DeliveredSql,
            new
            {
                integrationEvent.OrderId,
                TrackingNumber = TrackingOf(integrationEvent.TrackingNumber, integrationEvent.OrderId),
                integrationEvent.OccurredAt,
                Now = clock.GetUtcNow()
            },
            ct);

    public Task HandleAsync(ReceiptIssued integrationEvent, CancellationToken ct) =>
        WriteAsync(
            ReceiptIssuedSql,
            new { integrationEvent.OrderId, integrationEvent.OccurredAt, Now = clock.GetUtcNow() },
            ct);

    /// <summary>The write of the two events that carry the customer and the lines.</summary>
    private Task LinedAsync(
        string sql,
        Guid orderId,
        Guid customerId,
        decimal totalAmount,
        decimal? authorisationAmount,
        string? eventCurrency,
        string? breakdown,
        IEnumerable<ProjectedLine> lines,
        string contract,
        IReadOnlyList<Guid>? erasedUnder,
        DateTimeOffset occurredAt,
        CancellationToken ct,
        DateTimeOffset? priceHeldUntil = null)
    {
        // CK_Orders_Total holds the pair together, so a currency that cannot be stored takes its amounts with it.
        string? currency = CurrencyOf(eventCurrency, orderId);

        return AttributeAsync(
            sql,
            orderId,
            customerId,
            erasedUnder,
            occurredAt,
            new
            {
                OrderId = orderId,
                CustomerId = customerId,
                ErasedUnder = ErasedUnderJson(erasedUnder),
                Currency = currency,
                TotalAmount = currency is null ? (decimal?)null : totalAmount,
                Breakdown = currency is null ? null : breakdown,
                AuthorisationAmount = currency is null ? null : authorisationAmount,
                PriceHeldUntil = priceHeldUntil,
                OccurredAt = occurredAt,
                Now = clock.GetUtcNow(),
                Lines = LinesJson(lines, contract, orderId)
            },
            ct);
    }

    /// <summary>An Ordering event's write, then the owner it left, which a disagreeing event never moves.</summary>
    private async Task AttributeAsync(
        string sql,
        Guid orderId,
        Guid customerId,
        IReadOnlyList<Guid>? erasedUnder,
        DateTimeOffset sourcedAt,
        object parameters,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        if (customerId == Guid.Empty)
        {
            await connection.ExecuteAsync(
                new CommandDefinition(
                    DeleteAnonymisedSql,
                    new { OrderId = orderId, Now = clock.GetUtcNow() },
                    cancellationToken: ct));
            return;
        }

        Guid? kept = await connection.ExecuteScalarAsync<Guid?>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));

        // Asked after the write has committed, so an erasure that commits at any moment either finds the row to
        // delete or is seen here (ADR-097).
        if (await erased.IsErasedAsync(customerId, erasedUnder ?? [], sourcedAt, ct))
        {
            await connection.ExecuteAsync(
                new CommandDefinition(
                    DeleteErasedSql,
                    new { OrderId = orderId, CustomerId = customerId, Now = clock.GetUtcNow() },
                    cancellationToken: ct));
            return;
        }

        // A publisher defect if it ever differs; moving the order would show it to the wrong buyer (§10.7, §11.4).
        if (kept != customerId)
            CustomerMismatch(log, orderId, kept, customerId, null);
    }

    /// <summary>A payment's amount, written only with the currency that labels it, as the schema requires.</summary>
    private Task PaymentAsync(
        string sql,
        Guid orderId,
        string currency,
        decimal amount,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        // An amount whose currency cannot be stored would be a number nobody can render, so neither is written.
        string? paymentCurrency = CurrencyOf(currency, orderId);
        if (paymentCurrency is null)
            return Task.CompletedTask;

        return WriteAsync(
            sql,
            new
            {
                OrderId = orderId,
                PaymentCurrency = paymentCurrency,
                OccurredAt = occurredAt,
                Amount = amount,
                Now = clock.GetUtcNow()
            },
            ct);
    }

    private Task ProposalClosedAsync(
        Guid orderId,
        Guid proposalId,
        DateTimeOffset occurredAt,
        CancellationToken ct) =>
        WriteAsync(
            ProposalClosedSql,
            new { OrderId = orderId, ProposalId = proposalId, OccurredAt = occurredAt, Now = clock.GetUtcNow() },
            ct);

    private async Task WriteAsync(string sql, object parameters, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }

    private string? CurrencyOf(string? currency, Guid orderId) =>
        Fitting(currency, ProjectionLimits.CurrencyLength, "Currency", orderId);

    // The customer reads it, so it is held to an alphabet that links nowhere as well as the column (ADR-084).
    private string? TrackingOf(string? trackingNumber, Guid orderId) =>
        Fitting(
            trackingNumber,
            ProjectionLimits.TrackingNumberMaxLength,
            "TrackingNumber",
            orderId,
            PlainReference.IsWellFormed);

    /// <summary>Another service's text, kept only when non-blank and fitting; a stored one is never replaced.</summary>
    private string? Fitting(string? value, int width, string field, Guid orderId, Func<string, bool>? alphabet = null)
    {
        if (value is null)
            return null;

        if (!string.IsNullOrWhiteSpace(value) && value.Length <= width && (alphabet is null || alphabet(value)))
            return value;

        ValueDropped(log, field, orderId, width, null);
        return null;
    }

    /// <summary>The requests the order was placed after, as the column holds them: a JSON array.</summary>
    private static string ErasedUnderJson(IReadOnlyList<Guid>? erasedUnder) =>
        JsonSerializer.Serialize(erasedUnder ?? []);

    /// <summary>The lines as one parameter, numbered by their position in the event.</summary>
    /// <exception cref="ContractMappingException">A quantity finer than the column holds (ADR-282).</exception>
    private string LinesJson(IEnumerable<ProjectedLine> lines, string contract, Guid orderId) =>
        JsonSerializer.Serialize(lines.Select((line, index) => new
        {
            LineNumber = index + 1,
            line.LineId,
            line.ProductId,
            Unit = Fitting(line.Unit, ProjectionLimits.UnitMaxLength, "Unit", orderId),
            OrderedQuantity = ExactQuantity.Of(line.OrderedQuantity, contract),
            Quantity = ExactQuantity.Of(line.Quantity, contract),
            line.UnitPrice,
            line.DiscountAmount,
            line.TaxAmount,
            line.TaxRate
        }));

    /// <summary>What the total is made of, or null from a publisher that does not say all of it (ADR-341).</summary>
    private static string? BreakdownJson(
        decimal total,
        decimal? subtotal,
        decimal? discount,
        decimal? charges,
        decimal? tax,
        bool? pricesIncludeTax,
        IEnumerable<StoredCharge>? chargeLines,
        int? revision = null) =>
        subtotal is { } lines && discount is { } off && charges is { } charged && tax is { } taxed &&
        pricesIncludeTax is { } included && chargeLines is not null
            ? JsonSerializer.Serialize(
                new StoredBreakdown(lines, off, charged, taxed, included, [.. chargeLines], revision, total))
            : null;

    /// <summary>The lines a proposal would change, each naming the product it goes in place of.</summary>
    /// <exception cref="ContractMappingException">A quantity finer than the platform holds (ADR-282).</exception>
    private string ChangesJson(OrderAmendmentProposed proposed)
    {
        Dictionary<Guid, Guid> products = proposed.Lines.ToDictionary(l => l.LineId, l => l.ProductId);

        return JsonSerializer.Serialize(proposed.Lines
            .Where(line => line.Quantity != line.CurrentQuantity)
            .Select((line, index) => new
            {
                LineNumber = index + 1,
                line.ProductId,
                Unit = Fitting(line.Unit, ProjectionLimits.UnitMaxLength, "Unit", proposed.OrderId),
                CurrentQuantity = ExactQuantity.Of(line.CurrentQuantity, nameof(OrderAmendmentProposed)),
                Quantity = ExactQuantity.Of(line.Quantity, nameof(OrderAmendmentProposed)),
                line.UnitPrice,
                ReplacesProductId = line.ReplacesLineId is { } replaced && products.TryGetValue(replaced, out Guid id)
                    ? id
                    : (Guid?)null
            }));
    }

    private static ProjectedLine LineOf(PlacedLine l) =>
        new(
            l.LineId,
            l.ProductId,
            l.Unit,
            l.Quantity,
            l.Quantity,
            l.UnitPrice,
            l.DiscountAmount,
            l.TaxAmount,
            l.TaxRate);

    private static ProjectedLine LineOf(ConfirmedLine l) =>
        new(
            l.LineId,
            l.ProductId,
            l.Unit,
            l.Quantity,
            l.Quantity,
            l.UnitPrice,
            l.DiscountAmount,
            l.TaxAmount,
            l.TaxRate);

    private static ProjectedLine LineOf(AmendedLine l) =>
        new(
            l.LineId,
            l.ProductId,
            l.Unit,
            l.OrderedQuantity,
            l.Quantity,
            l.UnitPrice,
            l.DiscountAmount,
            l.TaxAmount,
            l.TaxRate);

    private static StoredCharge ChargeOf(PlacedCharge c) =>
        new(c.Kind, c.Amount, c.DiscountAmount, c.TaxAmount, c.TaxRate);

    private static StoredCharge ChargeOf(ConfirmedCharge c) =>
        new(c.Kind, c.Amount, c.DiscountAmount, c.TaxAmount, c.TaxRate);

    private static StoredCharge ChargeOf(AmendedCharge c) =>
        new(c.Kind, c.Amount, c.DiscountAmount, c.TaxAmount, c.TaxRate);

    /// <summary>What the three events whose lines are taken share, each in a line type of its own.</summary>
    private sealed record ProjectedLine(
        Guid LineId,
        Guid ProductId,
        string Unit,
        decimal OrderedQuantity,
        decimal Quantity,
        decimal UnitPrice,
        decimal? DiscountAmount,
        decimal? TaxAmount,
        decimal? TaxRate);
}
