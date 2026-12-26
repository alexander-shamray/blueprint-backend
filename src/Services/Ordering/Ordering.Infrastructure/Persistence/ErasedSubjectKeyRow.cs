using Common.Domain;

namespace Ordering.Infrastructure.Persistence;

/// <summary>That a subject was erased here, once however many requests named them.</summary>
/// <remarks>It names no request and no time, so it links no two audit rows (ADR-390).</remarks>
internal sealed class ErasedSubjectKeyRow
{
    // Fixed for good: a key made under another value is never found again. It keeps the keys from being joined with
    // another holder's.
    private static readonly Guid Salt = new("c3f1a7de-86b4-4e29-b0d5-72a94e1c6f38");

    public string SubjectKey { get; set; } = "";

    public static string KeyOf(Guid subjectId) => PersonalDataErasure.HashSubject(Salt, subjectId);
}
