using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Switching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Common.TestSupport;

/// <summary>§13.6's registration rules, over the <c>ServiceCollection</c> a service's own helpers fill.</summary>
/// <remarks>Each service host derives one with its own initialiser, and no fixture (ADR-266).</remarks>
public abstract class MetricsRegistrationTests<TInitialiser>
    where TInitialiser : class, IHostedService
{
    /// <summary>Types deliberately not forced, each with the reason the initialiser need not build it.</summary>
    protected virtual IReadOnlyDictionary<Type, string> NotForced => new Dictionary<Type, string>
    {
        [typeof(OperatorSwitchMetrics)] =
            "ConnectOperatorSwitch builds it with the bus, which OperatorSwitchMetricsTests holds; a host that " +
            "connects no switch to its bus has no endpoint to name"
    };

    /// <summary>Runs each host helper that registers a metrics type, over unreachable configuration (§12.4).</summary>
    protected abstract ServiceCollection BuildServices();

    /// <summary>The building blocks' types the host registers; a host that has no bus may lack the first.</summary>
    protected virtual IReadOnlyCollection<Type> SharedMetrics => [typeof(MessagingMetrics), typeof(RequestMetrics)];

    /// <summary>The metrics types those helpers register beside <see cref="SharedMetrics"/>.</summary>
    protected abstract IReadOnlyCollection<Type> OwnMetrics { get; }

    // The collection, not a built provider, which cannot enumerate its registrations.
    private Type[] Registered() =>
    [
        .. BuildServices()
            .Select(d => d.ServiceType)
            .Where(t => t.Name.EndsWith("Metrics", StringComparison.Ordinal))
            .Distinct()
    ];

    [Fact]
    public void Every_metrics_type_is_forced_or_has_a_stated_reason_not_to_be()
    {
        Type[] registered = Registered();

        HashSet<Type> forced =
        [
            .. typeof(TInitialiser)
                .GetConstructors()
                .Single()
                .GetParameters()
                .Select(p => p.ParameterType)
        ];

        // Both directions. Unforced-and-unexplained is the drift this exists
        // for; forced-but-unregistered is a host that will not start.
        registered
            .Where(t => !forced.Contains(t) && !NotForced.ContainsKey(t))
            .ShouldBeEmpty("add it to MetricsInitialiser, or to NotForced with a reason");

        forced.ShouldBeSubsetOf(registered);
    }

    /// <summary>The gate-coverage half: the selector finds the metrics types the service names.</summary>
    [Fact]
    public void The_metrics_selector_actually_selects_something()
    {
        Type[] known = [.. SharedMetrics, .. OwnMetrics];

        known.ShouldBeSubsetOf(Registered());
    }

    [Fact]
    public void The_initialiser_is_registered_as_a_hosted_service()
    {
        // ImplementationType rather than a resolve, which would pass if another line had constructed the type.
        BuildServices()
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType)
            .ShouldContain(typeof(TInitialiser));
    }
}
