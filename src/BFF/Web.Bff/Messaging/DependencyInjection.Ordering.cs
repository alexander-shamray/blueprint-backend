// Removed with: Ordering
using Common.Application;
using Common.Contracts;
using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using MassTransit;

namespace Web.Bff.Messaging;

// ADR-051's projection: its queues, and every event that writes its rows, whichever service publishes it (ADR-456).
public static partial class DependencyInjection
{
    /// <summary>§3.2's BFF row: the projection's events, each of which writes rows here and calls nothing.</summary>
    public const string EventsQueue = "bff-order-events";

    /// <summary>ADR-305's renames, on an endpoint no earlier release listens on, so none skips one (ADR-283).</summary>
    public const string ProductNamesQueue = "bff-product-names";

    /// <summary>ADR-329's packings, on an endpoint no earlier release listens on, as the renames are.</summary>
    public const string PackingsQueue = "bff-packing-events";

    /// <summary>ADR-335's proposals, on an endpoint no earlier release listens on, as the packings are, and ADR-416's
    /// prices.</summary>
    /// <remarks>The release before listens here and would skip a price, so none is published until this one is on every
    /// replica (ADR-026).</remarks>
    public const string AmendmentsQueue = "bff-amendment-events";

    /// <summary>ADR-366's issued receipts, on an endpoint no earlier release listens on, as the packings are.</summary>
    public const string ReceiptsQueue = "bff-receipt-events";

    /// <summary>ADR-177's partitions, well past the endpoint's concurrency, so two orders seldom share one.</summary>
    public const int OrderPartitions = 256;

    static partial void AddOrderConsumers(IBusRegistrationConfigurator x)
    {
        x.AddConsumer<IntegrationEventConsumer<OrderPlaced>>();
        x.AddConsumer<IntegrationEventConsumer<OrderConfirmed>>();
        x.AddConsumer<IntegrationEventConsumer<OrderAmended>>();
        x.AddConsumer<IntegrationEventConsumer<OrderPacked>>();
        x.AddConsumer<IntegrationEventConsumer<OrderAmendmentProposed>>();
        x.AddConsumer<IntegrationEventConsumer<OrderAmendmentAccepted>>();
        x.AddConsumer<IntegrationEventConsumer<OrderAmendmentClosed>>();
        x.AddConsumer<IntegrationEventConsumer<OrderPriceHoldExtended>>();
        x.AddConsumer<IntegrationEventConsumer<OrderPriceProposed>>();
        x.AddConsumer<IntegrationEventConsumer<OrderPriceProposalClosed>>();
        x.AddConsumer<IntegrationEventConsumer<OrderRepriced>>();
        x.AddConsumer<IntegrationEventConsumer<OrderCancelled>>();
        x.AddConsumer<IntegrationEventConsumer<PaymentAuthorised>>();
        x.AddConsumer<IntegrationEventConsumer<PaymentActionRequired>>();
        x.AddConsumer<IntegrationEventConsumer<PaymentCaptured>>();
        x.AddConsumer<IntegrationEventConsumer<PaymentRefunded>>();
        x.AddConsumer<IntegrationEventConsumer<ShipmentDispatched>>();
        x.AddConsumer<IntegrationEventConsumer<ShipmentDelivered>>();
        x.AddConsumer<IntegrationEventConsumer<ReceiptIssued>>();
        x.AddConsumer<IntegrationEventConsumer<ProductPublished>>();
        x.AddConsumer<IntegrationEventConsumer<ProductRenamed>>();
    }

    static partial void ReceiveOrderEvents(IRabbitMqBusFactoryConfigurator cfg, IBusRegistrationContext context)
    {
        cfg.ReceiveEndpoint(
            EventsQueue,
            e =>
            {
                // No redelivery, as no handler meets a wait (§9.8).
                e.UseMessageRetry(r =>
                {
                    // A fraction this release cannot store stays one on every attempt (§9.8, ADR-282).
                    r.Ignore<ContractMappingException>();

                    RetryPolicy.Standard(r);
                });

                // The inbox around the in-memory outbox, so its row commits after the flush (§9.8).
                e.UseInboxAndInMemoryOutbox(context);

                // One order's events one at a time in this host, so a pair published together waits here and
                // not on its row's lock (ADR-177). On the consumer's pipe, which the endpoint's retry wraps.
                IPartitioner byOrder = e.CreatePartitioner(OrderPartitions);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderPlaced>>(
                    context,
                    ByOrder<OrderPlaced>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<OrderConfirmed>>(
                    context,
                    ByOrder<OrderConfirmed>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<OrderAmended>>(
                    context,
                    ByOrder<OrderAmended>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<OrderCancelled>>(
                    context,
                    ByOrder<OrderCancelled>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<PaymentAuthorised>>(
                    context,
                    ByOrder<PaymentAuthorised>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<PaymentActionRequired>>(
                    context,
                    ByOrder<PaymentActionRequired>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<PaymentCaptured>>(
                    context,
                    ByOrder<PaymentCaptured>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<PaymentRefunded>>(
                    context,
                    ByOrder<PaymentRefunded>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<ShipmentDispatched>>(
                    context,
                    ByOrder<ShipmentDispatched>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<ShipmentDelivered>>(
                    context,
                    ByOrder<ShipmentDelivered>(byOrder, m => m.OrderId));
                e.ConfigureConsumer<IntegrationEventConsumer<ProductPublished>>(context);
            });

        cfg.ReceiveEndpoint(
            ProductNamesQueue,
            e =>
            {
                e.UseMessageRetry(RetryPolicy.Standard);

                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<ProductRenamed>>(context);
            });

        cfg.ReceiveEndpoint(
            PackingsQueue,
            e =>
            {
                e.UseMessageRetry(RetryPolicy.Standard);

                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<OrderPacked>>(context);
            });

        cfg.ReceiveEndpoint(
            AmendmentsQueue,
            e =>
            {
                e.UseMessageRetry(r =>
                {
                    // As on the events queue: a fraction too fine stays one on every attempt (ADR-282).
                    r.Ignore<ContractMappingException>();

                    RetryPolicy.Standard(r);
                });

                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentProposed>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentAccepted>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderAmendmentClosed>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderPriceHoldExtended>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderPriceProposed>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderPriceProposalClosed>>(context);
                e.ConfigureConsumer<IntegrationEventConsumer<OrderRepriced>>(context);
            });

        cfg.ReceiveEndpoint(
            ReceiptsQueue,
            e =>
            {
                e.UseMessageRetry(RetryPolicy.Standard);

                e.UseInboxAndInMemoryOutbox(context);

                e.ConfigureConsumer<IntegrationEventConsumer<ReceiptIssued>>(context);
            });
    }

    /// <summary>An order event's consumer, each delivery waiting for its order's partition (ADR-177).</summary>
    /// <remarks>Only the configuration, so each binding stays a line the messaging gate reads (§3.2).</remarks>
    private static Action<IConsumerConfigurator<IntegrationEventConsumer<T>>> ByOrder<T>(
        IPartitioner byOrder,
        Func<T, Guid> orderId)
        where T : class, IIntegrationEvent =>
        c => c.Message<T>(m => m.UsePartitioner(byOrder, x => orderId(x.Message)));
}
