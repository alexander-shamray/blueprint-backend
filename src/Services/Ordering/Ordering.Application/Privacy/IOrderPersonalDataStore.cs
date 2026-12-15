namespace Ordering.Application.Privacy;

/// <summary>What Ordering holds of a customer, erased in raw statements on the unit of work's transaction.</summary>
public interface IOrderPersonalDataStore
{
    /// <summary>
    /// Replaces the subject's id and the address on every order not placed under the request, keeping the financial
    /// record (ADR-099).
    /// </summary>
    Task<int> AnonymiseOrdersAsync(Guid subjectId, Guid requestId, CancellationToken ct);

    /// <summary>
    /// Takes the subject's id off the summaries of the orders the request erased, keeping the counted-once flags a
    /// delete would reset.
    /// </summary>
    Task<int> AnonymiseSummariesAsync(Guid subjectId, Guid requestId, CancellationToken ct);

    /// <summary>Deletes the subject's cart, which is no record of anything, one made since the request included
    /// (ADR-349).</summary>
    Task<int> DeleteCartAsync(Guid subjectId, CancellationToken ct);

    /// <summary>Deletes the links the subject made to their cart, and every returned copy they sent or were sent
    /// (ADR-355).</summary>
    Task<int> DeleteSharedCartsAsync(Guid subjectId, CancellationToken ct);

    /// <summary>Deletes what the subject buys regularly, and their choice to have it switched off unless they made it
    /// under the request (ADR-353).</summary>
    Task<int> DeleteRegularPurchasesAsync(Guid subjectId, Guid requestId, CancellationToken ct);
}
