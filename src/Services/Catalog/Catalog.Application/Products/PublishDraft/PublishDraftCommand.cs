using Common.Application;

namespace Catalog.Application.Products.PublishDraft;

/// <summary>Publish one of the caller's own drafts, raising what a one-step publication does (ADR-293).</summary>
/// <remarks>Keyed for <c>WithdrawProductCommand</c>'s reason: a repeat would otherwise answer a rule failure.</remarks>
public sealed record PublishDraftCommand(Guid CommandId, Guid ProductId) : ICommand<Result>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "catalog.product.publish_draft";
}
