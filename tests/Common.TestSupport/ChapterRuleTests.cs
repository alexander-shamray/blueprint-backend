using System.Reflection;
using Common.Contracts;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Common.TestSupport;

/// <summary>What a rule of <see cref="ChapterRules"/> reads, named by a service that holds none of it.</summary>
public enum RuleSubject
{
    DomainEvents,
    Repositories,
    Entities,
    QueryHandlers,
    StoredEnums
}

/// <summary><see cref="ChapterRules"/> over one service's Domain and Application types and its EF model.</summary>
/// <remarks>Each service derives one (ADR-265), with no fixture: the model is built and no connection opened.</remarks>
public abstract class ChapterRuleTests<TDbContext>
    where TDbContext : DbContext
{
    /// <summary>The service's Domain and Application projects, or the second alone where §4.1 gives no first.</summary>
    protected abstract IReadOnlyList<Assembly> Layers { get; }

    /// <summary>What the service holds none of; the first one it gains fails until its entry is dropped.</summary>
    protected virtual IReadOnlyCollection<RuleSubject> None => [];

    private IEnumerable<Type> Types => Layers.SelectMany(layer => layer.GetTypes());

    [Fact]
    public void No_domain_event_shares_a_name_with_an_integration_event() =>
        ShouldHold(
            ChapterRules.EventNames(Types, typeof(IIntegrationEvent).Assembly.GetTypes()),
            RuleSubject.DomainEvents);

    [Fact]
    public void No_repository_updates_lists_everything_or_returns_a_query() =>
        ShouldHold(ChapterRules.Repositories(Types), RuleSubject.Repositories);

    [Fact]
    public void Every_aggregate_setter_is_private() =>
        ShouldHold(ChapterRules.Setters(Types), RuleSubject.Entities);

    [Fact]
    public void No_aggregate_holds_another_by_object() =>
        ShouldHold(ChapterRules.References(Types), RuleSubject.Entities);

    [Fact]
    public void No_query_handler_takes_the_unit_of_work() =>
        ShouldHold(ChapterRules.QueryHandlers(Types), RuleSubject.QueryHandlers);

    [Fact]
    public void Every_enum_is_stored_by_name()
    {
        using TDbContext db = (TDbContext)Activator.CreateInstance(
            typeof(TDbContext),
            new DbContextOptionsBuilder<TDbContext>().UseSqlServer().Options)!;

        ShouldHold(ChapterRules.Enums(db.Model), RuleSubject.StoredEnums);
    }

    private void ShouldHold(RuleReading reading, RuleSubject subject)
    {
        IReadOnlyList<string> violations = reading.Violations(None.Contains(subject));

        violations.ShouldBeEmpty(string.Join("; ", violations));
    }
}
