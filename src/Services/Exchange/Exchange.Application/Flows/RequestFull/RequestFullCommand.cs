using Common.Application;

namespace Exchange.Application.Flows.RequestFull;

/// <summary>A person asks for everything to be read again.</summary>
/// <param name="Flow">A <c>FlowKind</c>'s name in lower case, or null for every flow.</param>
public sealed record RequestFullCommand(string? Flow = null) : ICommand<Result>;
