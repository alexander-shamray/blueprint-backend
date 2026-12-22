using System.Data.Common;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Receipts.Application.Privacy;

namespace Receipts.Infrastructure.Persistence;

/// <summary>Empties the customer's id and keeps the row: the empty id names nobody and, unlike null, is not "the
/// packing has not arrived yet".</summary>
internal sealed class SqlReceiptsPersonalDataStore(ReceiptsDbContext db) : IReceiptsPersonalDataStore
{
    // HOLDLOCK takes a range lock even where the subject has no order, held to the commit that writes the audit row:
    // a packing meanwhile waits, and its erased check then sees that row. An order listing the request was placed
    // under it and keeps its customer. The list goes with the customer, since it names them to whoever can join it
    // to an open request (ADR-141).
    private const string AnonymiseSql =
        """
        UPDATE receipts.Orders WITH (UPDLOCK, HOLDLOCK)
        SET CustomerId = '00000000-0000-0000-0000-000000000000', ErasedUnder = N'[]'
        WHERE CustomerId = @SubjectId
            AND NOT EXISTS (SELECT 1 FROM OPENJSON(ErasedUnder) AS u WHERE u.value = @RequestId);
        """;

    private const string AnonymiseOrderSql =
        """
        UPDATE receipts.Orders
        SET CustomerId = '00000000-0000-0000-0000-000000000000', ErasedUnder = N'[]'
        WHERE OrderId = @OrderId
            AND CustomerId = @CustomerId;
        """;

    // As the column's JSON spells a Guid, which is what an order's list is matched against.
    public Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
        ExecuteAsync(AnonymiseSql, new { SubjectId = subjectId, RequestId = requestId.ToString() }, ct);

    public Task<int> AnonymiseOrderAsync(Guid orderId, Guid customerId, CancellationToken ct) =>
        ExecuteAsync(AnonymiseOrderSql, new { OrderId = orderId, CustomerId = customerId }, ct);

    private async Task<int> ExecuteAsync(string sql, object parameters, CancellationToken ct)
    {
        // As in EfUnitOfWork.ExecuteRawAsync: with no transaction, the statement would autocommit outside the unit.
        IDbContextTransaction current = db.Database.CurrentTransaction ??
            throw new InvalidOperationException(
                "A customer's data is erased only inside the unit of work's transaction (§6.3).");

        DbConnection connection = db.Database.GetDbConnection();

        return await connection.ExecuteAsync(
            new CommandDefinition(sql, parameters, current.GetDbTransaction(), cancellationToken: ct));
    }
}
