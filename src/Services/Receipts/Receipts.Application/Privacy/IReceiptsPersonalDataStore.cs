namespace Receipts.Application.Privacy;

/// <summary>Whose an order is, taken off its record while the record and its receipts stay (ADR-366).</summary>
public interface IReceiptsPersonalDataStore
{
    /// <summary>Anonymises every order of the subject's but those placed under the request.</summary>
    Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct);

    /// <summary>Anonymises one order, where it is still the customer's.</summary>
    Task<int> AnonymiseOrderAsync(Guid orderId, Guid customerId, CancellationToken ct);
}
