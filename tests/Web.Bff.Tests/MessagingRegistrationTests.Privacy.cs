// Removed with: Privacy
using Common.Contracts.Privacy.V1;

namespace Web.Bff.Tests;

public sealed partial class MessagingRegistrationTests
{
    // §11.7's erasure request, which every holder consumes (ADR-092), and Privacy's close of it (ADR-139).
    static partial void AddErasureEvents(List<Type> events) =>
        events.AddRange([typeof(PersonalDataDeleteRequested), typeof(PersonalDataDeleteClosed)]);
}
