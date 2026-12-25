using Common.Domain;

namespace Notifications.Infrastructure.Persistence;

/// <summary>That a subject was erased here, once however many requests named them.</summary>
/// <remarks>It names no request and no time, so it links no two audit rows (ADR-390).</remarks>
internal sealed class ErasedSubjectKeyRow
{
    // Fixed for good: a key made under another value is never found again. It keeps the keys from being joined with
    // another holder's.
    private static readonly Guid Salt = new("5d0c7a52-3f0e-4c5b-9a86-1e4b7f2d9c63");

    public string SubjectKey { get; set; } = "";

    public static string KeyOf(Guid subjectId) => PersonalDataErasure.HashSubject(Salt, subjectId);
}
