using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts;

/// <summary>A cart as it is stored, for the view (§6.5).</summary>
public interface ICartReader
{
    Task<CartContents?> GetAsync(CustomerId customer, CancellationToken ct);

    Task<CartContents?> GetAsync(VisitorCartKey visitor, CancellationToken ct);
}

/// <summary><see cref="CartState"/>'s members of the same names, with nothing to change them by.</summary>
public sealed record CartContents(
    long Version,
    string Currency,
    IReadOnlyList<CartLine> Lines,
    IReadOnlyList<string> Codes,
    CartDestination? Destination);
