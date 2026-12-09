using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Application.Products.SetSuspension;

/// <summary>
/// Loads a published product the caller may suspend on the command's side, and lets the aggregate set the flag: the
/// source's on the caller's own (§11.4), the operator's on any seller's (ADR-301).
/// </summary>
public sealed class SetSuspensionHandler(IProductRepository products, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<SetSuspensionCommand, Result>
{
    /// <summary>
    /// <c>CatalogPermissions.Admin</c>'s claim, spelled here since Application cannot reference Api; a Catalog.Api
    /// test holds the two equal (§11.4).
    /// </summary>
    public const string OperatorPermission = "catalog:admin";

    public async Task<Result> HandleAsync(SetSuspensionCommand command, CancellationToken ct)
    {
        Result<Product> loaded = command.Side == SuspensionSide.Operator
            ? await ProductOwnership.OverriddenAsync(products, currentUser, OperatorPermission, command.ProductId, ct)
            : await ProductOwnership.WritableAsync(products, currentUser, command.ProductId, ct);
        if (loaded.IsFailure)
            return Result.Failure(loaded.Error);

        Product product = loaded.Value;

        // Rule failures rather than the aggregate's guard, since the request was well-formed (§10.5). A bound
        // product's source is the external system, so its flag is not the seller's to set (ADR-283).
        if (product.Status != ProductStatus.Published)
            return Result.Failure(ProductErrors.Draft);
        if (command.Side == SuspensionSide.Source && product.IsBound)
            return Result.Failure(ProductErrors.OwnedBySource);

        // Non-null by the validator's NotNull, which runs before any handler (§6.3).
        product.SetSuspended(command.Side, command.Suspended!.Value, clock.GetUtcNow());

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success();
    }
}
