using Common.Application;

namespace Ordering.Application.RegularPurchases.GetRegularPurchases;

/// <summary>What the caller buys regularly, as of now.</summary>
public sealed record GetRegularPurchasesQuery : IQuery<RegularPurchasesView>;
