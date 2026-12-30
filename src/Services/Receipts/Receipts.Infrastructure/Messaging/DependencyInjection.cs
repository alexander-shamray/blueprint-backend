using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Outbox;
using JasperFx.CodeGeneration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;

namespace Receipts.Infrastructure.Messaging;

/// <summary>§9's bus, per service because its consumers and receive endpoints are its own (§9.6).</summary>
/// <remarks>On Wolverine as a trial, beside services on MassTransit, with the names it gave (ADR-436).</remarks>
public static class DependencyInjection
{
    /// <summary>§3.2's Consumes column; one queue, as each event dispatches a command with no failure branch.</summary>
    public const string EventsQueue = "receipts-events";

    /// <summary>§11.7's erasure request, on its own endpoint so no other consumer's failure holds it.</summary>
    public const string PrivacyQueue = "receipts-privacy";

    /// <summary>The readiness check's name (§13.5).</summary>
    public const string HealthCheck = "wolverine-bus";

    // What MassTransit takes at once on this machine, which Wolverine would take one at a time.
    private static readonly ushort Concurrency = (ushort)Math.Max(Environment.ProcessorCount * 2, 16);

    public static IServiceCollection AddWolverineMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Eager, so a host with no broker configured does not start; an empty environment variable counts as none.
        string? connectionString = configuration.GetConnectionString("RabbitMq");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:RabbitMq is not configured. The bus cannot start without it (§13.5).");
        }

        Uri broker = new(connectionString);
        HashSet<ServiceDescriptor> before = [.. services];

        services.AddWolverine(
            ExtensionDiscovery.ManualOnly,
            options =>
            {
                options.ServiceName = "Receipts";
                options.ApplicationAssembly = typeof(DependencyInjection).Assembly;
                options.Discovery.DisableConventionalDiscovery();

                // Every handler is a MessageHandler<T> and compiles nothing, yet the default mode refuses to start
                // without the package that would compile one.
                options.CodeGeneration.TypeLoadMode = TypeLoadMode.Static;

                // Wolverine carries messages and no more: §9.4's outbox and §9.5's inbox stay the stores.
                options.Durability.Mode = DurabilityMode.Solo;
                options.Durability.DurabilityAgentEnabled = false;
                options.DefaultExecutionTimeout = Timeout.InfiniteTimeSpan;

                options.Policies.OnAnyException().RetryWithCooldown(RetryPolicy.Standard);

                RabbitMqTransportExpression rabbit = options
                    .UseRabbitMq(factory => BusStarter.Dial(factory, broker))
                    .AutoProvision()

                    // Two names outside this account's grant (ADR-036): nothing here awaits a reply, and each endpoint
                    // has an error queue of its own in place of one the whole broker shares.
                    .DisableSystemRequestReplyQueueDeclaration()
                    .DisableDeadLetterQueueing()

                    // Off by default, and §9.4 marks a row processed on the strength of the send returning.
                    .ConfigureChannelCreation(channel =>
                    {
                        channel.PublisherConfirmationsEnabled = true;
                        channel.PublisherConfirmationTrackingEnabled = true;
                    });

                options.AddMessageHandler(new UnhandledHandler());

                new Endpoint(services, options, rabbit, EventsQueue)
                    .Consumes<OrderPacked>()
                    .Consumes<OrderCancelled>()
                    .Consumes<PaymentCaptured>()
                    .Consumes<PaymentRefunded>()
                    .Listen();

                // §11.7's erasure request, which every holder of personal data consumes (ADR-092).
                new Endpoint(services, options, rabbit, PrivacyQueue)
                    .Consumes<PersonalDataDeleteRequested>()
                    .Consumes<PersonalDataDeleteClosed>()
                    .Listen();
            });

        // Wolverine's own hosted services, which BusStarter runs once the broker answers.
        ServiceDescriptor[] started =
            [.. services.Where(d => d.ServiceType == typeof(IHostedService) && !before.Contains(d))];
        foreach (ServiceDescriptor hosted in started)
            services.Remove(hosted);

        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<BusStarter>(sp, broker));
        services.AddHostedService(sp => sp.GetRequiredService<BusStarter>());
        services.AddHealthChecks().AddCheck<BusStarter>(HealthCheck, tags: ["ready", "wolverine"]);

        services.AddSingleton<BrokerSends>();
        services.AddSingleton<IBrokerPublisher>(sp => sp.GetRequiredService<BrokerSends>());
        services.AddSingleton<Parking>();
        services.AddScoped<HeldSends>();

        return services;
    }

    /// <summary>One receive endpoint with the topology MassTransit declares for it, names and bindings both.</summary>
    private sealed class Endpoint(
        IServiceCollection services,
        WolverineOptions options,
        RabbitMqTransportExpression rabbit,
        string queue)
    {
        private readonly List<Type> _consumed = [];

        public Endpoint Consumes<TEvent>()
            where TEvent : class, IIntegrationEvent
        {
            _consumed.Add(typeof(TEvent));
            services.AddScoped<EventConsumer<TEvent>>();
            options.AddMessageHandler(new EventHandler<TEvent>());
            rabbit.BindExchange(Wire.ExchangeOf(typeof(TEvent))).ToExchange(queue, "");
            return this;
        }

        public void Listen()
        {
            rabbit.BindExchange(queue).ToQueue(queue, "");
            rabbit.BindExchange($"{queue}_skipped").ToQueue($"{queue}_skipped", "");

            options
                .ListenToRabbitQueue(queue)
                .ProcessInline()
                .PreFetchCount(Concurrency)
                .ConsumerDispatchConcurrency(Concurrency)

                // Keeps the exchange a delivery came through, and puts no argument on a queue that exists without one.
                .DeadLetterQueueing(new DeadLetterQueue($"{queue}_error", DeadLetterQueueMode.InteropFriendly)
                {
                    BindingName = "",
                    KeepOriginalMessage = true
                })
                .UseInterop((runtime, endpoint) => Wire.Incoming(runtime, endpoint, _consumed));
        }
    }
}
