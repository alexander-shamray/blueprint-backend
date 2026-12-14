using Common.Application;

namespace Ordering.Application.Carts.SetCartLine;

/// <summary>Puts a product in the caller's cart at this quantity, whatever it was at (ADR-349).</summary>
public sealed record SetCartLineCommand(Guid ProductId, decimal Quantity, string Currency)
    : ICommand<Result>, ICartLineChange;
