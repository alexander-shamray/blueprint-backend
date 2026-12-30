using Common.Application;
using Microsoft.Extensions.Logging;

namespace Ordering.Application.Orders.FlagOrderForReview;

/// <summary>§9.6's escalation: an operations row for work the workflow cannot finish, and no aggregate.</summary>
/// <remarks>
/// Written through <see cref="IUnitOfWork"/>, inside §6.3's transaction; <c>IDbConnectionFactory</c> belongs to
/// queries and projections (§6.5, ADR-018). The reason codes are argued in §9.6.
/// </remarks>
public sealed class FlagOrderForReviewHandler(
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<FlagOrderForReviewHandler> log)
    : ICommandHandler<FlagOrderForReviewCommand, Result>
{
    public async Task<Result> HandleAsync(FlagOrderForReviewCommand command, CancellationToken ct)
    {
        await OrderReviews.RaiseAsync(unitOfWork, clock, log, command.OrderId, command.Reason, ct);

        return Result.Success();
    }
}
