using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.SetVisitorCartTerms;

/// <summary>Replaces what a visitor's price turns on beside the lines; what is left out is taken away.</summary>
public sealed record SetVisitorCartTermsCommand(
    VisitorCartKey? Cart,
    string Currency,
    IReadOnlyList<string>? Codes,
    CartDestination? Destination) : ICommand<Result>, ICartTermsChange;
