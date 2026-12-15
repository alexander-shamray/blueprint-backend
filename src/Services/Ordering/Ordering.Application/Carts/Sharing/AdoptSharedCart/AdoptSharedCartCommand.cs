using Common.Application;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Sharing.AdoptSharedCart;

/// <summary>Makes the caller's cart a copy of a shared one, which is theirs from then on (ADR-355).</summary>
/// <param name="Replace">True to give up the lines the caller's cart holds already.</param>
public sealed record AdoptSharedCartCommand(SharedCartKey? Key, bool Replace) : ICommand<Result>;
