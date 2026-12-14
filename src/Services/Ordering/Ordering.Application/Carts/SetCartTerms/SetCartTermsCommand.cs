using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.SetCartTerms;

/// <summary>Replaces what the cart's price turns on beside its lines; what is left out is taken away.</summary>
public sealed record SetCartTermsCommand(
    string Currency,
    IReadOnlyList<string>? Codes = null,
    CartDestination? Destination = null) : ICommand<Result>, ICartTermsChange;
