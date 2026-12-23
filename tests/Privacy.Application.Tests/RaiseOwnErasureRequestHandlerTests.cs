using Common.Application;
using Microsoft.Extensions.Options;
using Privacy.Application.ErasureRequests;
using Privacy.Application.ErasureRequests.RaiseOwnErasureRequest;
using Privacy.Domain.ErasureRequests;
using Shouldly;
using Xunit;

namespace Privacy.Application.Tests;

/// <summary>ADR-374: the request is about the caller, and the command has nowhere to say otherwise.</summary>
public class RaiseOwnErasureRequestHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly FakeRequests _requests = new();

    [Fact]
    public async Task The_request_is_about_the_caller_as_a_customer()
    {
        Result<Guid> result = await RaiseAsync();

        ErasureRequest added = _requests.Added.ShouldHaveSingleItem();
        result.Value.ShouldBe(added.Id);
        added.SubjectId.ShouldBe(Customer);
        added.SubjectKind.ShouldBe(SubjectKind.Customer);
    }

    [Fact]
    public void The_command_names_no_subject()
    {
        // §11.4: the absence is the mechanism, so a member added here is a subject somebody can bind.
        typeof(RaiseOwnErasureRequestCommand).GetProperties().ShouldBeEmpty();
    }

    private Task<Result<Guid>> RaiseAsync() =>
        new RaiseOwnErasureRequestHandler(
            _requests,
            new Caller(),
            Options.Create(new PrivacyOptions { Responders = ["ordering"], CompletionSlo = TimeSpan.FromDays(30) }),
            new FixedClock(Now))
            .HandleAsync(new RaiseOwnErasureRequestCommand(), TestContext.Current.CancellationToken);

    private sealed class Caller : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid Id => Customer;

        public bool TryGetId(out Guid id)
        {
            id = Customer;
            return true;
        }

        public bool HasPermission(string permission) => false;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
