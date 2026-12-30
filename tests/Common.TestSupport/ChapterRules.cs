using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Common.Application;
using Common.Contracts;
using Common.Domain;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Common.TestSupport;

/// <summary>What one rule read, and each thing among it that breaks the rule.</summary>
public sealed record RuleReading(string Rule, IReadOnlyList<string> Read, IReadOnlyList<string> Offenders)
{
    /// <summary>The offenders, and the reading itself where it is not what the service declares.</summary>
    public IReadOnlyList<string> Violations(bool declaredEmpty)
    {
        // A rule that read nothing is as green as one that holds, so an empty reading has to be declared.
        IEnumerable<string> reading = (Read.Count, declaredEmpty) switch
        {
            (0, false) => ["it found nothing to read: hand it the right types, or declare that the service has none"],
            ( > 0, true) => [$"the service declares it has none and holds {Read[0]}: drop the declaration"],
            _ => []
        };

        return [.. reading.Concat(Offenders).Select(violation => $"{Rule}: {violation}")];
    }
}

/// <summary>The chapters' rules a service's own types and EF model can break, each read by reflection.</summary>
/// <remarks>What a rule cannot see is stated in the section it names (§5.5, §5.6, §5.7, §6.3, §7.2).</remarks>
public static partial class ChapterRules
{
    private const BindingFlags Declared =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>§5.5: a domain event and an integration event never share a type name.</summary>
    public static RuleReading EventNames(IEnumerable<Type> types, IEnumerable<Type> contracts)
    {
        ILookup<string, Type> published = Concrete<IIntegrationEvent>(contracts).ToLookup(type => type.Name);
        Type[] raised = [.. Concrete<IDomainEvent>(types)];

        // With no contract to compare with, nothing was read whatever the service raises.
        return new RuleReading(
            "§5.5, a domain event and an integration event never share a type name",
            published.Count == 0 ? [] : Names(raised),
            [
                .. raised.SelectMany(type =>
                    published[type.Name].Select(contract => $"{type.FullName} is named as {contract.FullName} is"))
            ]);
    }

    /// <summary>§5.6: a repository offers no update, no whole table and no query of the caller's own.</summary>
    public static RuleReading Repositories(IEnumerable<Type> types)
    {
        Type[] repositories =
        [
            .. types.Where(type => type.IsInterface &&
                type.Name.Split('`')[0].EndsWith("Repository", StringComparison.Ordinal))
        ];

        return new RuleReading(
            "§5.6, a repository has no Update, GetAll or Find(Expression) and returns no IQueryable",
            Names(repositories),
            [
                .. repositories.SelectMany(repository => repository
                    .GetInterfaces()
                    .Prepend(repository)
                    .SelectMany(contract => contract.GetMethods())
                    .Where(OpensTheTable)
                    .Select(method => $"{repository.FullName} has {method.Name}"))
            ]);
    }

    /// <summary>§5.7: an aggregate's state is set by its own methods alone.</summary>
    /// <remarks>Each entity's own members, so <see cref="Entity{TId}"/>'s protected one is not read (§5.7).</remarks>
    public static RuleReading Setters(IEnumerable<Type> types)
    {
        Type[] entities = [.. types.Where(IsEntity)];

        return new RuleReading(
            "§5.7, an aggregate's setters are private",
            Names(entities),
            [
                .. entities.SelectMany(entity => entity
                    .GetProperties(Declared)
                    .Where(property => property.SetMethod is { IsPrivate: false })
                    .Select(property => $"{entity.FullName}.{property.Name} has a setter that is not private")),
                .. entities.SelectMany(entity => entity
                    .GetFields(Declared)
                    .Where(field => field is { IsPrivate: false, IsInitOnly: false })
                    .Select(field => $"{entity.FullName}.{field.Name} is a field others can write"))
            ]);
    }

    /// <summary>§5.4 and §5.7: another aggregate is referenced by its ID, never by object.</summary>
    /// <remarks>Read from each root through every type it holds, then from each entity no root holds. A child may name
    /// its own root, which is no other aggregate (§5.4).</remarks>
    public static RuleReading References(IEnumerable<Type> types)
    {
        Type[] entities = [.. types.Where(IsEntity)];
        List<string> offenders = [];
        HashSet<Type> held = [];

        foreach (Type start in entities.OrderByDescending(IsRoot))
        {
            if (IsRoot(start) || !held.Contains(start))
                offenders.AddRange(ForeignRoots(start, held));
        }

        return new RuleReading(
            "§5.4 and §5.7, another aggregate is referenced by ID, never by object",
            Names(entities),
            [.. offenders.Distinct()]);
    }

    /// <summary>§6.3: a query handler never takes the unit of work.</summary>
    public static RuleReading QueryHandlers(IEnumerable<Type> types)
    {
        Type[] handlers =
        [
            .. types.Where(type => type is { IsInterface: false, IsAbstract: false } && type
                .GetInterfaces()
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQueryHandler<,>)))
        ];

        return new RuleReading(
            "§6.3, a query handler never takes IUnitOfWork",
            Names(handlers),
            [
                .. handlers
                    .Where(handler => handler
                        .GetConstructors(Declared)
                        .SelectMany(constructor => constructor.GetParameters())
                        .Any(parameter => Mentions<IUnitOfWork>(parameter.ParameterType)))
                    .Select(handler => $"{handler.FullName} takes it")
            ]);
    }

    /// <summary>§7.2: an enum is stored by name, never by number.</summary>
    public static RuleReading Enums(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        IProperty[] enums =
        [
            .. model
                .GetEntityTypes()
                .SelectMany(entity => entity.GetFlattenedProperties())
                .Where(property => EnumOf(property) is not null)
                .Distinct()
        ];

        return new RuleReading(
            "§7.2, an enum is stored by name, never by number",
            [.. enums.Select(Column)],
            [.. enums.Where(property => !StoredByName(property)).Select(p => $"{Column(p)} is not stored by name")]);
    }

    private static bool OpensTheTable(MethodInfo method) =>
        UpdateOrWholeTable().IsMatch(method.Name) ||
        Mentions<IQueryable>(method.ReturnType) ||
        method.GetParameters().Any(parameter => Mentions<Expression>(parameter.ParameterType));

    // The whole word at the start, so GetForUpdateAsync, a locked read, is no update.
    [GeneratedRegex("^(Update|GetAll)(?![a-z])")]
    private static partial Regex UpdateOrWholeTable();

    private static IEnumerable<string> ForeignRoots(Type start, HashSet<Type> held)
    {
        HashSet<Type> seen = [start];
        Queue<Type> pending = new([start]);

        while (pending.TryDequeue(out Type? holder))
        {
            foreach ((string member, Type type) in Members(holder))
            {
                foreach (Type named in Unwrapped(type))
                {
                    if (IsRoot(named))
                    {
                        if (holder == start || !IsRoot(start) || !named.IsAssignableFrom(start))
                            yield return $"{holder.FullName}.{member} holds {named.FullName}";
                    }
                    else if (named.Assembly == start.Assembly && seen.Add(named))
                    {
                        held.Add(named);
                        pending.Enqueue(named);
                    }
                }
            }
        }
    }

    // Every base's own too, since a base's private field is no member of the type derived from it.
    private static IEnumerable<(string Name, Type Type)> Members(Type holder)
    {
        for (Type? type = holder; type is not null; type = type.BaseType)
        {
            foreach (PropertyInfo property in type.GetProperties(Declared))
                yield return (property.Name, property.PropertyType);

            foreach (FieldInfo field in type.GetFields(Declared))
            {
                // An auto-property's own field, which its property has already named.
                if (!field.Name.EndsWith("k__BackingField", StringComparison.Ordinal))
                    yield return (field.Name, field.FieldType);
            }
        }
    }

    private static bool Mentions<T>(Type type) => Unwrapped(type).Any(named => named.IsAssignableTo(typeof(T)));

    // The type and every type it is built from, so a list, an array, a Task or a nullable hides nothing.
    private static IEnumerable<Type> Unwrapped(Type type) =>
        (type.HasElementType ? [type.GetElementType()!] : type.GetGenericArguments())
            .SelectMany(Unwrapped)
            .Prepend(type);

    private static IEnumerable<Type> Concrete<T>(IEnumerable<Type> types) =>
        types.Where(type => type is { IsInterface: false, IsAbstract: false } && type.IsAssignableTo(typeof(T)));

    private static bool IsRoot(Type type) => !type.IsInterface && type.IsAssignableTo(typeof(IAggregateRoot));

    private static bool IsEntity(Type type)
    {
        for (Type? parent = type.BaseType; parent is not null; parent = parent.BaseType)
        {
            if (parent.IsGenericType && parent.GetGenericTypeDefinition() == typeof(Entity<>))
                return true;
        }

        return false;
    }

    // Text that is no number, so a converter that spells the number out is refused with the number itself.
    private static bool StoredByName(IProperty property)
    {
        ValueConverter? converter =
            (property.GetElementType()?.GetTypeMapping() ?? property.GetTypeMapping()).Converter;

        return converter is not null && Enum
            .GetValues(EnumOf(property)!)
            .Cast<object>()
            .All(value => converter.ConvertToProvider(value) is string text && !long.TryParse(text, out _));
    }

    // A primitive collection's elements too, which it stores one by one.
    private static Type? EnumOf(IProperty property)
    {
        Type type = property.GetElementType()?.ClrType ?? property.ClrType;
        type = Nullable.GetUnderlyingType(type) ?? type;

        return type.IsEnum ? type : null;
    }

    private static string Column(IProperty property) => $"{property.DeclaringType.DisplayName()}.{property.Name}";

    private static string[] Names(IEnumerable<Type> types) => [.. types.Select(type => type.FullName ?? type.Name)];
}
