using Common.Application;
using Web.Bff.Persistence;

namespace Web.Bff.Addresses;

/// <summary>Every <see cref="Error"/> the saved addresses return, constructed here and nowhere else (§10.5).</summary>
public static class SavedAddressErrors
{
    /// <summary>Nothing is saved under the id: never, or deleted, or erased; the three read alike (§10.9).</summary>
    public static readonly Error NotFound = Error.NotFound("address.not_found", "No address is saved here.");

    /// <summary>A save under a new id past the book's bound; one under an id already there is a replacement.</summary>
    public static readonly Error BookFull = Error.Rule(
        "address.book_full",
        $"A customer keeps at most {AddressLimits.MaxPerCustomer} addresses. Delete one first.");
}
