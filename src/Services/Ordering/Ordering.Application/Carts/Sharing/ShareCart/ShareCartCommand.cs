using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Sharing.ShareCart;

/// <summary>Makes a link to what is in the caller's cart now (ADR-355).</summary>
public sealed record ShareCartCommand : ICommand<Result<CartShared>>;

public sealed record CartShared(SharedCartKey Key, DateTimeOffset ExpiresAt);
