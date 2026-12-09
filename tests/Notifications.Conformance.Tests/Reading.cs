using System.Net;

namespace Notifications.Conformance.Tests;

/// <summary>What the protocol's document says of an answer's shape, each rule failing with its own sentence.</summary>
internal static class Reading
{
    public static void Expect(bool holds, string rule)
    {
        if (!holds)
            throw new ConformanceException(rule);
    }

    /// <summary>A 202 whose status is <c>accepted</c>.</summary>
    public static void Accepted(Answer answer, string act) =>
        Answered(answer, HttpStatusCode.Accepted, "accepted", act);

    /// <summary>A 422 whose status is <c>refused</c>.</summary>
    public static void Refused(Answer answer, string act) =>
        Answered(answer, HttpStatusCode.UnprocessableEntity, "refused", act);

    /// <summary>The key is not the provider's: a 401 or a 403, which the document treats alike.</summary>
    public static void KeyRefused(Answer answer, string act) =>
        Expect(
            answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"{act} answered {(int)answer.Status}, neither 401 nor 403.");

    /// <summary>A 200 whose status is a non-empty word: the document keeps any word it does not know.</summary>
    public static void Read(Answer answer, string act) =>
        Expect(
            answer.Status == HttpStatusCode.OK && !string.IsNullOrEmpty(answer.Text("status")),
            $"{act} answered {(int)answer.Status} with status '{answer.Text("status")}', not 200 and a status word.");

    /// <summary>A 404, the provider holding no status under the id, or a 405, its serving no read.</summary>
    public static void NotHeld(Answer answer, string act) =>
        Expect(
            answer.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
            $"{act} answered {(int)answer.Status}, not 404.");

    private static void Answered(Answer answer, HttpStatusCode status, string stated, string act) =>
        Expect(
            answer.Status == status && answer.Text("status") == stated,
            $"{act} answered {(int)answer.Status} with status '{answer.Text("status")}', not {(int)status} {stated}.");
}
