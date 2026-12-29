using Common.Application;
using Common.TestSupport;
using Common.Web.Tests.SliceProbes.Pack;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What <see cref="SliceRule"/> names, over slices shaped for the purpose (ADR-431).</summary>
public class SliceRuleTests
{
    public sealed record Asked : IQuery<int>;

    public sealed record Happened;

    public sealed class AskedHandler : IQueryHandler<Asked, int>
    {
        public Task<int> HandleAsync(Asked query, CancellationToken ct) => Task.FromResult(0);
    }

    public sealed class HappenedHandler : IIntegrationEventHandler<Happened>
    {
        public Task HandleAsync(Happened integrationEvent, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class HappenedProjection : IProjectionHandler<Happened>
    {
        public Task HandleAsync(Happened domainEvent, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class HappenedMapper : ICommandMessageMapper<Happened, PackCommand>
    {
        public PackCommand Map(Happened message) => new();
    }

    [Fact]
    public void Every_kind_of_type_the_scan_registers_is_a_handler_to_the_rule()
    {
        IReadOnlyList<Type> handlers = SliceRule.Handlers(typeof(SliceRuleTests).Assembly);

        Type[] unseen =
        [
            .. PluggableInterfaces.All.Where(open => !handlers.Any(handler => handler
                .GetInterfaces()
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == open)))
        ];

        unseen.ShouldBeEmpty($"no probe the rule selects implements: {string.Join(", ", unseen.Select(t => t.Name))}");
    }

    [Fact]
    public void A_handler_named_or_left_outside_its_slice_is_refused_and_nothing_else_is()
    {
        // Spelled out, since a typeof here would make this class one of the offenders.
        const string probes = "Common.Web.Tests.SliceProbes";
        const string named = $"names {probes}.Pack.PackHandler, another slice's handler";

        SliceRule.Offenders(typeof(SliceRuleTests).Assembly).ShouldBe(
            [
                $"{probes}.PackAll.CallsPackHandler {named}",
                $"{probes}.Ship.CallsPackHandlerAfterAnAwait {named}",
                $"{probes}.Ship.CallsPackHandlerInALambda {named}",
                $"{probes}.Ship.HoldsPackHandler {named}",
                $"{probes}.Ship.StrayHandler is not in the namespace of {probes}.Pack.PackCommand, which it handles"
            ],
            ignoreOrder: true);
    }
}
