using Common.Application;

namespace Exchange.Application.Sales.CloseDocument;

/// <summary>A person says a refusal was dealt with at the source by hand.</summary>
public sealed record CloseDocumentCommand(Guid DocumentId) : ICommand<Result>;
