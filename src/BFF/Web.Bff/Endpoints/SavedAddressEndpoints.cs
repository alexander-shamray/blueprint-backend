using Common.Application;
using Common.Web;
using FluentValidation;
using Web.Bff.Addresses;

namespace Web.Bff.Endpoints;

/// <summary>E.6.12's address book, the caller's own and served from this host's schema.</summary>
public static class SavedAddressEndpoints
{
    public static void MapSavedAddressEndpoints(this IEndpointRouteBuilder app)
    {
        MapBook(app);
        MapSingular(app);
    }

    private static void MapBook(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/saved-addresses")
            .WithTags("SavedAddress")
            // Fail closed at the group (§11.4); the subject below is the principal's, never the request's.
            .RequireAuthorization();

        group
            .MapGet(
                "/",
                async (ICurrentUser user, SavedAddressStore store, CancellationToken ct) =>
                    Results.Ok(
                        user.TryGetId(out Guid customer)
                            ? await store.ListAsync(customer, ct)
                            : new AddressBook([])))
            .WithName("ListSavedAddresses");

        // The client mints the id, so a repeat of a lost first save replaces it rather than adding a second (§8.5).
        group
            .MapPut(
                "/{id:guid}",
                async (
                    Guid id,
                    SavedAddress request,
                    IValidator<SavedAddress> validator,
                    ICurrentUser user,
                    SavedAddressStore store,
                    CancellationToken ct) =>
                {
                    await validator.ValidateAndThrowAsync(request, ct);

                    return (await store.SaveAsync(user.Id, id, request.Normalised(), ct)).ToHttpResult();
                })
            .RetrySafe(RetrySafety.Convergent)
            .WithName("PutAddressBookEntry");

        group
            .MapDelete(
                "/{id:guid}",
                async (Guid id, ICurrentUser user, SavedAddressStore store, CancellationToken ct) =>
                {
                    await store.DeleteAsync(user.Id, id, ct);

                    return Results.NoContent();
                })
            .RetrySafe(RetrySafety.Convergent)
            .WithName("DeleteAddressBookEntry");
    }

    // One fixed entry of the same book, for a client that keeps a single address (ADR-272).
    private static void MapSingular(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/saved-address")
            .WithTags("SavedAddress")
            .RequireAuthorization();

        group
            .MapGet(
                "/",
                async (ICurrentUser user, SavedAddressStore store, CancellationToken ct) =>
                    (user.TryGetId(out Guid customer)
                        ? await store.FindAsync(customer, SavedAddressStore.SingularId, ct)
                        : Result.Failure<SavedAddress>(SavedAddressErrors.NotFound)).ToHttpResult())
            .WithName("GetSavedAddress");

        group
            .MapPut(
                "/",
                async (
                    SavedAddress request,
                    IValidator<SavedAddress> validator,
                    ICurrentUser user,
                    SavedAddressStore store,
                    CancellationToken ct) =>
                {
                    await validator.ValidateAndThrowAsync(request, ct);

                    Result<AddressBookEntry> saved =
                        await store.SaveAsync(user.Id, SavedAddressStore.SingularId, request.Normalised(), ct);

                    return saved.IsSuccess ? Results.Ok(saved.Value.Address) : saved.ToHttpResult();
                })
            // A PUT replaces: the same request leaves the row the first left (§8.5).
            .RetrySafe(RetrySafety.Convergent)
            .WithName("PutSavedAddress");

        group
            .MapDelete(
                "/",
                async (ICurrentUser user, SavedAddressStore store, CancellationToken ct) =>
                {
                    await store.DeleteAsync(user.Id, SavedAddressStore.SingularId, ct);

                    return Results.NoContent();
                })
            .RetrySafe(RetrySafety.Convergent)
            .WithName("DeleteSavedAddress");
    }
}
