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

    private static void Answered(Answer answer, HttpStatusCode status, string stated, string act) =>
        Expect(
            answer.Status == status && answer.Text("status") == stated,
            $"{act} answered {(int)answer.Status} with status '{answer.Text("status")}', not {(int)status} {stated}.");
}
