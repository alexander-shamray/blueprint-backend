using Common.Application;

namespace Exchange.Application.Sales.ResendDocument;

/// <summary>A person sends a refused document again, once what it was refused for is mended.</summary>
public sealed record ResendDocumentCommand(Guid DocumentId) : ICommand<Result<ResentDocument>>;

/// <summary>The document sent in place of the refused one.</summary>
public sealed record ResentDocument(Guid DocumentId, long Number);
