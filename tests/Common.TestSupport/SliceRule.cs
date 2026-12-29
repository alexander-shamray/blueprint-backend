using System.Reflection;
using Common.Application;
using NetArchTest.Rules;

namespace Common.TestSupport;

/// <summary>ADR-431's rule over an Application project: a slice holds its message and its handler is its own.</summary>
/// <remarks>
/// A slice is a namespace. Two references may go unseen (ADR-431): a <c>const</c> read off a handler, whose value the
/// compiler copies, and one made only inside an async lambda (§4.2).
/// </remarks>
public static class SliceRule
{
    private static readonly Type[] MessageHandlers = [typeof(ICommandHandler<,>), typeof(IQueryHandler<,>)];

    /// <summary>Every concrete type that implements one of <see cref="PluggableInterfaces"/>, public or not.</summary>
    public static IReadOnlyList<Type> Handlers(Assembly application) =>
    [
        .. application
            .GetTypes()
            .Where(type => !type.IsAbstract && Pluggable(type).Any())
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
    ];

    /// <summary>Each handler apart from its command or query, and each type naming another slice's handler.</summary>
    public static IReadOnlyList<string> Offenders(Assembly application) =>
        [.. Handlers(application).SelectMany(handler => Strays(handler).Concat(Intruders(application, handler)))];

    private static IEnumerable<string> Strays(Type handler) =>
        Pluggable(handler)
            .Where(contract => MessageHandlers.Contains(contract.GetGenericTypeDefinition()))
            .Select(contract => contract.GetGenericArguments()[0])
            .Where(message => message.Namespace != handler.Namespace)
            .Select(message => $"{handler.FullName} is not in the namespace of {message.FullName}, which it handles");

    // Compared here and not by NetArchTest's namespace predicate, which matches a prefix: GetProduct is GetProducts'.
    private static IEnumerable<string> Intruders(Assembly application, Type handler) =>
        Types
            .InAssembly(application)
            .That().HaveDependencyOn(handler.FullName!)
            .GetTypes()
            .Where(type => type.Namespace != handler.Namespace)
            .Select(type => $"{type.FullName} names {handler.FullName}, another slice's handler");

    private static IEnumerable<Type> Pluggable(Type type) =>
        type
            .GetInterfaces()
            .Where(i => i.IsGenericType && PluggableInterfaces.All.Contains(i.GetGenericTypeDefinition()));
}
