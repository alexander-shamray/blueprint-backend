using System.Linq.Expressions;
using Common.Application;
using Common.Contracts;
using Common.Domain;
using Common.TestSupport;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What each of <see cref="ChapterRules"/> names, over types that break it or stay inside it.</summary>
public class ChapterRulesTests
{
    public enum Phase
    {
        Open,
        Closed
    }

    [Fact]
    public void A_domain_event_named_as_a_contract_is_refused_and_a_suffixed_one_is_not()
    {
        RuleReading reading = ChapterRules.EventNames(
            [typeof(Raised.Shipped), typeof(Raised.ShippedDomainEvent)],
            [typeof(Published.Shipped)]);

        reading.Offenders.ShouldBe(
            [$"{typeof(Raised.Shipped).FullName} is named as {typeof(Published.Shipped).FullName} is"]);
        reading.Violations(declaredEmpty: false).ShouldHaveSingleItem().ShouldStartWith("§5.5");
    }

    [Fact]
    public void Event_names_with_no_contract_to_compare_with_are_an_empty_reading() =>
        ChapterRules.EventNames([typeof(Raised.Shipped)], []).Read.ShouldBeEmpty();

    [Fact]
    public void A_repository_that_opens_the_table_is_refused_and_a_locked_or_keyed_read_is_not()
    {
        RuleReading reading = ChapterRules.Repositories([typeof(IOpenRepository), typeof(IClosedRepository)]);

        reading.Read.Count.ShouldBe(2);
        reading.Offenders.ShouldBe(
            [
                Has(nameof(IOpenRepository.Update)),
                Has(nameof(IOpenRepository.GetAllAsync)),
                Has(nameof(IOpenRepository.FindAsync)),
                Has(nameof(IOpenRepository.Matching)),
                Has("get_Everything"),
                Has(nameof(IUpdatesInBulk.UpdateRangeAsync))
            ],
            ignoreOrder: true);
        reading.Violations(declaredEmpty: false).ShouldAllBe(violation => violation.StartsWith("§5.6"));

        static string Has(string method) => $"{typeof(IOpenRepository).FullName} has {method}";
    }

    [Fact]
    public void A_generic_repository_is_read_as_any_other_is() =>
        ChapterRules.Repositories([typeof(IAnyRepository<>)]).Offenders.ShouldHaveSingleItem().ShouldEndWith("GetAll");

    [Fact]
    public void A_setter_or_field_others_can_write_is_refused_and_a_private_or_inherited_one_is_not()
    {
        RuleReading reading = ChapterRules.Setters([typeof(Writable), typeof(Closed), typeof(NoEntity)]);

        string writable = typeof(Writable).FullName!;
        reading.Read.ShouldBe([writable, typeof(Closed).FullName!]);
        reading.Offenders.ShouldBe(
            [
                $"{writable}.Public has a setter that is not private",
                $"{writable}.Internal has a setter that is not private",
                $"{writable}.Protected has a setter that is not private",
                $"{writable}.Initialised has a setter that is not private",
                $"{writable}.Field is a field others can write"
            ],
            ignoreOrder: true);
        reading.Violations(declaredEmpty: false).ShouldAllBe(violation => violation.StartsWith("§5.7"));
    }

    [Fact]
    public void Another_aggregate_held_by_object_is_refused_wherever_the_aggregate_holds_it()
    {
        RuleReading reading = ChapterRules.References(
            [typeof(Holder), typeof(HolderLine), typeof(Loose), typeof(Closed)]);

        string closed = typeof(Closed).FullName!;
        reading.Offenders.ShouldBe(
            [
                $"{typeof(Holder).FullName}._field holds {closed}",
                $"{typeof(Holder).FullName}.Property holds {closed}",
                $"{typeof(Holder).FullName}.Listed holds {closed}",
                $"{typeof(Holder).FullName}.Parent holds {typeof(Holder).FullName}",
                $"{typeof(HolderLine).FullName}.Array holds {closed}",
                $"{typeof(HolderDetail).FullName}.Nested holds {closed}",
                $"{typeof(Loose).FullName}.Owner holds {closed}"
            ],
            ignoreOrder: true);
        reading.Violations(declaredEmpty: false).ShouldAllBe(violation => violation.StartsWith("§5.4 and §5.7"));
    }

    [Fact]
    public void A_child_that_names_its_own_root_is_not_refused() =>
        ChapterRules.References([typeof(Root), typeof(RootLine)]).Offenders.ShouldBeEmpty();

    [Fact]
    public void A_query_handler_that_takes_the_unit_of_work_is_refused_and_a_command_handler_is_not()
    {
        RuleReading reading = ChapterRules.QueryHandlers(
            [typeof(TakesUnit), typeof(TakesUnitLazily), typeof(TakesNothing), typeof(CommandTakesUnit)]);

        reading.Read.Count.ShouldBe(3);
        reading.Offenders.ShouldBe(
            [$"{typeof(TakesUnit).FullName} takes it", $"{typeof(TakesUnitLazily).FullName} takes it"]);
        reading.Violations(declaredEmpty: false).ShouldAllBe(violation => violation.StartsWith("§6.3"));
    }

    [Fact]
    public void An_enum_stored_as_a_number_is_refused_and_one_stored_by_name_is_not()
    {
        using EnumContext db = new(new DbContextOptionsBuilder<EnumContext>().UseSqlServer().Options);

        RuleReading reading = ChapterRules.Enums(db.Model);

        reading.Read.Count.ShouldBe(7);
        reading.Offenders.Select(offender => offender.Split(' ')[0].Split('.')[^1]).ShouldBe(
            [
                nameof(EnumRow.Number),
                nameof(EnumRow.MaybeNumber),
                nameof(EnumRow.SpeltNumber),
                nameof(EnumRow.Numbers),
                nameof(EnumPart.Inner)
            ],
            ignoreOrder: true);
        reading.Violations(declaredEmpty: false).ShouldAllBe(violation => violation.StartsWith("§7.2"));
    }

    [Fact]
    public void Every_rule_fails_on_an_empty_selection_unless_the_service_declares_it()
    {
        using EmptyContext db = new(new DbContextOptionsBuilder<EmptyContext>().UseSqlServer().Options);

        RuleReading[] readings =
        [
            ChapterRules.EventNames([], [typeof(Published.Shipped)]),
            ChapterRules.Repositories([]),
            ChapterRules.Setters([]),
            ChapterRules.References([]),
            ChapterRules.QueryHandlers([]),
            ChapterRules.Enums(db.Model)
        ];

        foreach (RuleReading reading in readings)
        {
            reading.Violations(declaredEmpty: false).ShouldHaveSingleItem().ShouldContain("found nothing to read");
            reading.Violations(declaredEmpty: true).ShouldBeEmpty();
        }
    }

    [Fact]
    public void A_declaration_the_service_has_outgrown_is_refused() =>
        ChapterRules
            .Setters([typeof(Closed)])
            .Violations(declaredEmpty: true)
            .ShouldHaveSingleItem()
            .ShouldContain($"holds {typeof(Closed).FullName}");

    [Fact]
    public void Every_service_runs_the_rules()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Platform.slnx")))
            root = root.Parent;

        root.ShouldNotBeNull($"no Platform.slnx above {AppContext.BaseDirectory}");
        string tests = Path.Combine(root.FullName, "tests");

        string[] services =
        [
            .. Directory
                .GetDirectories(Path.Combine(root.FullName, "src", "Services"))
                .Where(service => Directory.EnumerateFiles(service, "*.csproj", SearchOption.AllDirectories).Any())
                .Select(service => Path.GetFileName(service))
        ];

        string[] without =
        [
            .. services.Where(service => !Directory
                .GetDirectories(tests, $"{service}.*")
                .Select(project => Path.Combine(project, "ChapterRuleTests.cs"))
                .Any(suite => File.Exists(suite) &&
                    File.ReadAllText(suite).Contains(
                        $": ChapterRuleTests<{service}DbContext>",
                        StringComparison.Ordinal)))
        ];

        // The solution's own folders, so a walk that finds nothing passes only where the solution holds nothing.
        const string opens = "<Folder Name=\"/src/Services/";
        services.ShouldBe(
            File.ReadLines(Path.Combine(root.FullName, "Platform.slnx"))
                .Select(line => line.Trim())
                .Where(line => line.StartsWith(opens, StringComparison.Ordinal) &&
                    line.EndsWith("/\">", StringComparison.Ordinal))
                .Select(line => line[opens.Length..^"/\">".Length]),
            ignoreOrder: true);
        without.ShouldBeEmpty($"no ChapterRuleTests under tests/: {string.Join(", ", without)}");
    }

    private static class Raised
    {
        public sealed record Shipped(DateTimeOffset OccurredAt) : IDomainEvent;

        public sealed record ShippedDomainEvent(DateTimeOffset OccurredAt) : IDomainEvent;
    }

    private static class Published
    {
        public sealed record Shipped(Guid MessageId, Guid CorrelationId, DateTimeOffset OccurredAt)
            : IIntegrationEvent;
    }

    private interface IUpdatesInBulk
    {
        Task UpdateRangeAsync(CancellationToken ct);
    }

    private interface IOpenRepository : IUpdatesInBulk
    {
        IQueryable<Closed> Everything { get; }

        void Update(Closed closed);

        Task<IReadOnlyList<Closed>> GetAllAsync(CancellationToken ct);

        Task<Closed?> FindAsync(Expression<Func<Closed, bool>> predicate, CancellationToken ct);

        Task<IQueryable<Closed>> Matching(string name);
    }

    private interface IAnyRepository<T>
    {
        IReadOnlyList<T> GetAll();
    }

    private interface IClosedRepository
    {
        Task<Closed?> GetAsync(Guid id, CancellationToken ct);

        Task<Closed?> GetForUpdateAsync(Guid id, CancellationToken ct);

        Task<Closed?> FindAsync(string channel, string reference, CancellationToken ct);

        Task<IReadOnlyList<Closed>> GetUpdatedSinceAsync(DateTimeOffset moment, CancellationToken ct);

        void Add(Closed closed);
    }

    private abstract class Writable : Entity<Guid>
    {
        internal int Field = 1;

        public int Public { get; set; }

        public int Internal { get; internal set; }

        public int Protected { get; private protected set; }

        public int Initialised { get; init; }
    }

    private sealed class Closed : AggregateRoot<Guid>
    {
        private readonly List<int> _values = [];

        public int Private { get; private set; }

        public IReadOnlyList<int> Values => _values;
    }

    private sealed class NoEntity
    {
        public int Public { get; set; }
    }

    private sealed class Holder : AggregateRoot<Guid>
    {
        private readonly Closed _field;

        private Holder(Closed field) => _field = field;

        public Guid ClosedId { get; private set; }

        public Closed Property => _field;

        public IReadOnlyList<Closed> Listed { get; private set; } = [];

        public Holder? Parent { get; private set; }

        public IReadOnlyList<HolderLine> Lines { get; private set; } = [];
    }

    private sealed class HolderLine : Entity<Guid>
    {
        public Holder? Owner { get; private set; }

        public Closed[] Array { get; private set; } = [];

        public HolderDetail? Detail { get; private set; }
    }

    private sealed record HolderDetail(Closed Nested);

    private sealed class Loose : Entity<Guid>
    {
        public Closed? Owner { get; private set; }
    }

    private sealed class Root : AggregateRoot<Guid>
    {
        public IReadOnlyList<RootLine> Lines { get; private set; } = [];
    }

    private sealed class RootLine : Entity<Guid>
    {
        public Root? Owner { get; private set; }
    }

    private sealed record Asked : IQuery<int>;

    private sealed record Told : ICommand<int>;

    private sealed class TakesUnit(IUnitOfWork unit) : IQueryHandler<Asked, int>
    {
        public Task<int> HandleAsync(Asked query, CancellationToken ct) => Task.FromResult(unit.GetHashCode());
    }

    private sealed class TakesUnitLazily(Lazy<IUnitOfWork> unit) : IQueryHandler<Asked, int>
    {
        public Task<int> HandleAsync(Asked query, CancellationToken ct) => Task.FromResult(unit.GetHashCode());
    }

    private sealed class TakesNothing : IQueryHandler<Asked, int>
    {
        public Task<int> HandleAsync(Asked query, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class CommandTakesUnit(IUnitOfWork unit) : ICommandHandler<Told, int>
    {
        public Task<int> HandleAsync(Told command, CancellationToken ct) => Task.FromResult(unit.GetHashCode());
    }

    private sealed class EnumRow
    {
        public int Id { get; set; }

        public Phase Number { get; set; }

        public Phase? MaybeNumber { get; set; }

        public Phase SpeltNumber { get; set; }

        public Phase Named { get; set; }

        public Phase? MaybeNamed { get; set; }

        public List<Phase> Numbers { get; set; } = [];

        public EnumPart Part { get; set; } = new();
    }

    private sealed class EnumPart
    {
        public Phase Inner { get; set; }
    }

    private sealed class EnumContext(DbContextOptions<EnumContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<EnumRow>(row =>
            {
                row.Property(r => r.SpeltNumber).HasConversion(
                    phase => ((int)phase).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    text => (Phase)int.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
                row.Property(r => r.Named).HasConversion<string>();
                row.Property(r => r.MaybeNamed).HasConversion<string>();
                row.ComplexProperty(r => r.Part);
            });
    }

    private sealed class EmptyContext(DbContextOptions<EmptyContext> options) : DbContext(options);
}
