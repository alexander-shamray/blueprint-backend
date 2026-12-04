using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Intents.ApplyStartResult;

/// <summary>The second unit of an authorisation: records what the provider answered to Start.</summary>
public sealed record ApplyStartResultCommand(Guid OrderId, StartResult Answer) : ICommand<Result>;
