using Common.Application;

namespace Ordering.Application.Carts.Sharing.ReturnSharedCart;

/// <summary>Sends the caller's copy back to whoever shared it, and answers how many products it differs in
/// (ADR-355).</summary>
public sealed record ReturnSharedCartCommand : ICommand<Result<int>>;
