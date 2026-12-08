using System.Data;
using System.Data.Common;
using System.Text.Json;
using Common.Application;
using Dapper;
using Web.Bff.Persistence;
using Web.Bff.Privacy;

namespace Web.Bff.Addresses;

/// <summary>§10.9's operations over <c>bff.SavedAddresses</c>, each bound to a customer the caller never
/// names.</summary>
public sealed class SavedAddressStore(IDbConnectionFactory connections, TimeProvider clock)
{
    /// <summary>The address <c>/v1/saved-address</c> names, an ordinary entry of the book (ADR-272).</summary>
    public static readonly Guid SingularId = Guid.Empty;

    // In the record's own order, which Dapper matches its constructor by.
    private const string Columns =
        """
        Line1,
        Line2,
        City,
        PostalCode,
        Country,
        Apartment,
        Entrance,
        Floor,
        EntryCode,
        CourierComment,
        LeaveAtDoor,
        Latitude,
        Longitude
        """;

    private const string ReadSql =
        $"""
        SELECT
            {Columns}
        FROM bff.SavedAddresses
        WHERE CustomerId = @CustomerId
            AND AddressId = @AddressId;
        """;

    private const string ListSql =
        $"""
        SELECT
            AddressId,
            {Columns}
        FROM bff.SavedAddresses
        WHERE CustomerId = @CustomerId
        ORDER BY SavedAt DESC, AddressId;
        """;

    /// <summary>
    /// The customer's whole range, held to the commit even where it is empty, so an erasure's delete waits for the
    /// save or the save waits for the erasure's audit row and then reads it (ADR-135), and two saves cannot both
    /// take the book's last place.
    /// </summary>
    private const string LockSql =
        """
        SELECT AddressId
        FROM bff.SavedAddresses WITH (UPDLOCK, HOLDLOCK)
        WHERE CustomerId = @CustomerId;
        """;

    private const string SaveSql =
        """
        MERGE bff.SavedAddresses WITH (HOLDLOCK) AS target
        USING (SELECT CustomerId = @CustomerId, AddressId = @AddressId) AS source
            ON target.CustomerId = source.CustomerId
            AND target.AddressId = source.AddressId
        WHEN MATCHED THEN
            UPDATE SET
                Line1          = @Line1,
                Line2          = @Line2,
                City           = @City,
                PostalCode     = @PostalCode,
                Country        = @Country,
                Apartment      = @Apartment,
                Entrance       = @Entrance,
                Floor          = @Floor,
                EntryCode      = @EntryCode,
                CourierComment = @CourierComment,
                LeaveAtDoor    = @LeaveAtDoor,
                Latitude       = @Latitude,
                Longitude      = @Longitude,
                SavedAt        = @SavedAt,
                ErasedUnder    = @ErasedUnder
        WHEN NOT MATCHED THEN
            INSERT (
                CustomerId,
                AddressId,
                Line1,
                Line2,
                City,
                PostalCode,
                Country,
                Apartment,
                Entrance,
                Floor,
                EntryCode,
                CourierComment,
                LeaveAtDoor,
                Latitude,
                Longitude,
                SavedAt,
                ErasedUnder)
            VALUES (
                @CustomerId,
                @AddressId,
                @Line1,
                @Line2,
                @City,
                @PostalCode,
                @Country,
                @Apartment,
                @Entrance,
                @Floor,
                @EntryCode,
                @CourierComment,
                @LeaveAtDoor,
                @Latitude,
                @Longitude,
                @SavedAt,
                @ErasedUnder);
        """;

    private const string DeleteSql =
        """
        DELETE FROM bff.SavedAddresses
        WHERE CustomerId = @CustomerId
            AND AddressId = @AddressId;
        """;

    public async Task<AddressBook> ListAsync(Guid customerId, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        IEnumerable<AddressBookEntry> entries =
            await connection.QueryAsync<Guid, SavedAddress, AddressBookEntry>(
                new CommandDefinition(ListSql, new { CustomerId = customerId }, cancellationToken: ct),
                (id, address) => new AddressBookEntry(id, address),
                splitOn: nameof(SavedAddress.Line1));

        return new AddressBook([.. entries]);
    }

    public async Task<Result<SavedAddress>> FindAsync(Guid customerId, Guid addressId, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        SavedAddress? row = await connection.QuerySingleOrDefaultAsync<SavedAddress>(
            new CommandDefinition(
                ReadSql,
                new { CustomerId = customerId, AddressId = addressId },
                cancellationToken: ct));

        return row is null
            ? Result.Failure<SavedAddress>(SavedAddressErrors.NotFound)
            : Result.Success(row);
    }

    /// <summary>
    /// Replaces whatever the customer had under the id, stamped with the erasures already applied to them, which
    /// each keep it; a repeat of the same request leaves the same row.
    /// </summary>
    public async Task<Result<AddressBookEntry>> SaveAsync(
        Guid customerId,
        Guid addressId,
        SavedAddress address,
        CancellationToken ct)
    {
        // The base type, for the asynchronous open, begin and commit that IDbConnection lacks.
        await using DbConnection connection = (DbConnection)connections.Create();
        await connection.OpenAsync(ct);
        await using DbTransaction transaction = await connection.BeginTransactionAsync(ct);

        List<Guid> held =
        [
            .. await connection.QueryAsync<Guid>(
                new CommandDefinition(LockSql, new { CustomerId = customerId }, transaction, cancellationToken: ct))
        ];

        if (held.Count >= AddressLimits.MaxPerCustomer && !held.Contains(addressId))
            return Result.Failure<AddressBookEntry>(SavedAddressErrors.BookFull);

        // One instant for the stamp and the save: the row is stamped with what was asked as of when it was taken
        // (ADR-139).
        DateTimeOffset savedAt = clock.GetUtcNow();
        IReadOnlyList<Guid> erasedUnder =
            await SqlErasedSubjects.RequestsNamingAsync(connection, transaction, customerId, savedAt, ct);

        await connection.ExecuteAsync(
            new CommandDefinition(
                SaveSql,
                new
                {
                    CustomerId = customerId,
                    AddressId = addressId,
                    address.Line1,
                    address.Line2,
                    address.City,
                    address.PostalCode,
                    address.Country,
                    address.Apartment,
                    address.Entrance,
                    address.Floor,
                    address.EntryCode,
                    address.CourierComment,
                    address.LeaveAtDoor,
                    address.Latitude,
                    address.Longitude,
                    SavedAt = savedAt,
                    ErasedUnder = JsonSerializer.Serialize(erasedUnder)
                },
                transaction,
                cancellationToken: ct));

        await transaction.CommitAsync(ct);

        return Result.Success(new AddressBookEntry(addressId, address));
    }

    /// <summary>Deletes the customer's row, if any; a customer with none is as they asked to be left.</summary>
    public async Task DeleteAsync(Guid customerId, Guid addressId, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                DeleteSql,
                new { CustomerId = customerId, AddressId = addressId },
                cancellationToken: ct));
    }
}
