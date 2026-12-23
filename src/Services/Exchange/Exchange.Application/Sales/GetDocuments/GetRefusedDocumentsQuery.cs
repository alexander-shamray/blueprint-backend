using Common.Application;

namespace Exchange.Application.Sales.GetDocuments;

/// <summary>The documents a person has to act on, the oldest first.</summary>
public sealed record GetRefusedDocumentsQuery(string? Cursor, int Limit) : IQuery<CursorPage<RefusedDocumentDto>>;

/// <param name="Accepted">Whether the document itself was taken and a status of it was not; such a one is closed and
/// never resent.</param>
/// <param name="Reason">The connector's code, or one of this service's.</param>
public sealed record RefusedDocumentDto(
    Guid DocumentId,
    Guid OrderId,
    Guid LocationId,
    long Number,
    bool Accepted,
    string Reason,
    string? Message,
    DateTimeOffset WrittenAt);
