using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Sharing.GetSharedCart;

/// <summary>What a link shows whoever holds it, priced now (ADR-355).</summary>
public sealed record GetSharedCartQuery(SharedCartKey? Key) : IQuery<Result<SharedCartView>>;
