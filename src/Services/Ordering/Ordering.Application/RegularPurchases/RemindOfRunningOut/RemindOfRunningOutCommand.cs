using Common.Application;

namespace Ordering.Application.RegularPurchases.RemindOfRunningOut;

/// <summary>The pass found a customer due a reminder (ADR-364).</summary>
public sealed record RemindOfRunningOutCommand(Guid CustomerId) : ICommand<Result>;
