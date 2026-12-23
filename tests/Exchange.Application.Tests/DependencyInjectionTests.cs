using Common.Application;
using Exchange.Application.Flows.RecordFailure;
using Exchange.Application.Flows.RecordPage;
using Exchange.Application.Flows.RequestFull;
using Exchange.Application.Sales.CloseDocument;
using Exchange.Application.Sales.RecordAnswer;
using Exchange.Application.Sales.RecordOrderCancelled;
using Exchange.Application.Sales.RecordOrderPacked;
using Exchange.Application.Sales.RecordShipmentDelivered;
using Exchange.Application.Sales.ResendDocument;
using Exchange.Application.Sales.WriteDocuments;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Exchange.Application.Tests;

/// <summary>Asserted on the collection, not a built provider: registration order is pipeline order (§6.3).</summary>
public class DependencyInjectionTests
{
    [Fact]
    public void AddExchangeApplication_registers_the_dispatcher_scoped()
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        ServiceDescriptor dispatcher = services
            .Where(d => d.ServiceType == typeof(IDispatcher))
            .ShouldHaveSingleItem();
        dispatcher.Lifetime.ShouldBe(ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddExchangeApplication_registers_the_system_clock()
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        ServiceDescriptor clock = services
            .Where(d => d.ServiceType == typeof(TimeProvider))
            .ShouldHaveSingleItem();
        clock.Lifetime.ShouldBe(ServiceLifetime.Singleton);
        clock.ImplementationInstance.ShouldBeSameAs(TimeProvider.System);
    }

    [Fact]
    public void AddExchangeApplication_registers_the_request_metrics_singleton()
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        ServiceDescriptor metrics = services
            .Where(d => d.ServiceType == typeof(RequestMetrics))
            .ShouldHaveSingleItem();
        metrics.Lifetime.ShouldBe(ServiceLifetime.Singleton);
    }

    [Fact]
    public void AddExchangeApplication_registers_the_real_domain_event_dispatcher_scoped()
    {
        // §4.2 registers IDomainEventDispatcher in Application, beside AddDispatcher.
        ServiceCollection services = new();

        services.AddExchangeApplication();

        ServiceDescriptor dispatcher = services
            .Where(d => d.ServiceType == typeof(IDomainEventDispatcher))
            .ShouldHaveSingleItem();
        dispatcher.Lifetime.ShouldBe(ServiceLifetime.Scoped);

        // Named, not merely counted, since a null object would satisfy every other assertion here.
        dispatcher.ImplementationType!.Name.ShouldBe("DomainEventDispatcher");
    }

    [Fact]
    public void AddExchangeApplication_registers_the_projection_registry_scoped()
    {
        // Scoped, not singleton: the registry resolves scoped handlers (§7.5).
        ServiceCollection services = new();

        services.AddExchangeApplication();

        services
            .Where(d => d.ServiceType == typeof(IProjectionRegistry))
            .ShouldHaveSingleItem()
            .Lifetime.ShouldBe(ServiceLifetime.Scoped);
    }

    [Fact]
    public void AddExchangeApplication_registers_the_allow_list_mapper()
    {
        // Explicit rather than scanned, since this registration decides what Exchange publishes (§9.3).
        ServiceCollection services = new();

        services.AddExchangeApplication();

        services
            .Where(d => d.ServiceType == typeof(IIntegrationEventMapper))
            .ShouldHaveSingleItem()
            .ImplementationType!.Name.ShouldBe("ExchangeIntegrationEventMapper");
    }

    [Fact]
    public void AddExchangeApplication_registers_the_four_behaviours_in_pipeline_order()
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        IEnumerable<Type?> behaviours = services
            .Where(d => d.ServiceType == typeof(IPipelineBehavior<,>))
            .Select(d => d.ImplementationType);

        behaviours.ShouldBe(
            [
                typeof(LoggingBehavior<,>),
                typeof(ValidationBehavior<,>),
                typeof(IdempotencyBehavior<,>),
                typeof(TransactionBehavior<,>)
            ],
            "all four, in pipeline order (§6.3) — idempotency claims its key inside validation, " +
            "so a malformed command is refused without burning one, and outside the transaction, " +
            "so the claim is held before any work starts");
    }

    [Fact]
    public void AddExchangeApplication_registers_the_key_carrier_the_two_behaviours_share()
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        ServiceDescriptor carrier = services
            .Where(d => d.ServiceType == typeof(IdempotencyContext))
            .ShouldHaveSingleItem();

        carrier.Lifetime.ShouldBe(
            ServiceLifetime.Scoped,
            "a singleton would carry one command's key into every other command in the process");
    }

    [Theory]
    [InlineData(typeof(RecordPageCommand))]
    [InlineData(typeof(RecordFailureCommand))]
    [InlineData(typeof(RequestFullCommand))]
    [InlineData(typeof(RecordOrderPackedCommand))]
    [InlineData(typeof(RecordOrderCancelledCommand))]
    [InlineData(typeof(RecordShipmentDeliveredCommand))]
    [InlineData(typeof(WriteDocumentsCommand))]
    [InlineData(typeof(RecordAnswerCommand))]
    [InlineData(typeof(CloseDocumentCommand))]
    [InlineData(typeof(ResendDocumentCommand), typeof(Result<ResentDocument>))]
    public void AddExchangeApplication_registers_each_command_handler_scoped(Type command, Type? result = null)
    {
        ServiceCollection services = new();

        services.AddExchangeApplication();

        services
            .Where(d => d.ServiceType == typeof(ICommandHandler<,>).MakeGenericType(command, result ?? typeof(Result)))
            .ShouldHaveSingleItem()
            .Lifetime.ShouldBe(ServiceLifetime.Scoped);
    }
}
