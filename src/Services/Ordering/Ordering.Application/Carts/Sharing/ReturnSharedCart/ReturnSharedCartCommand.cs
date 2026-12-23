using Common.Application;

namespace Ordering.Application.Carts.Sharing.ReturnSharedCart;

/// <summary>Sends the caller's copy back to whoever shared it, and answers how many products it differs in
/// (ADR-355).</summary>
/// <param name="Token">The link the caller means, as sent, or null to name none. As sent, so that one no link could
/// carry is refused rather than taken for none.</param>
public sealed record ReturnSharedCartCommand(string? Token) : ICommand<Result<int>>;
