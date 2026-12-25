using Common.Application;
using Microsoft.Extensions.Options;
using Privacy.Application.ErasureRequests;
using Privacy.Application.ErasureRequests.RaiseErasureRequest;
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

    [Fact]
    public async Task A_repeat_inside_the_bound_after_the_close_answers_with_the_closed_request()
    {
        ErasureRequest closed = HoldClosed(Now - RaiseOwnErasureRequestHandler.RepeatBound + TimeSpan.FromSeconds(1));

        Result<Guid> result = await RaiseAsync();

        result.Value.ShouldBe(closed.Id);
        _requests.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_repeat_once_the_bound_has_passed_raises_a_new_request()
    {
        ErasureRequest closed = HoldClosed(Now - RaiseOwnErasureRequestHandler.RepeatBound);

        Result<Guid> result = await RaiseAsync();

        result.Value.ShouldNotBe(closed.Id);
        _requests.Added.ShouldHaveSingleItem().Id.ShouldBe(result.Value);
    }

    [Fact]
    public async Task An_operators_request_is_raised_however_recent_the_close()
    {
        ErasureRequest closed = HoldClosed(Now);

        Result<Guid> result = await new RaiseErasureRequestHandler(
            _requests,
            Settings,
            new FixedClock(Now))
            .HandleAsync(new RaiseErasureRequestCommand(Customer, null), TestContext.Current.CancellationToken);

        result.Value.ShouldNotBe(closed.Id);
        _requests.Added.ShouldHaveSingleItem().Id.ShouldBe(result.Value);
    }

    private static IOptions<PrivacyOptions> Settings => Options.Create(
        new PrivacyOptions { Responders = ["ordering"], CompletionSlo = TimeSpan.FromDays(30) });

    private ErasureRequest HoldClosed(DateTimeOffset closedAt)
    {
        ErasureRequest request = ErasureRequest.Raise(
            Guid.CreateVersion7(),
            Customer,
            ["ordering"],
            TimeSpan.FromDays(30),
            closedAt);
        request.RecordCompletion("ordering", 0, closedAt);
        request.Status.ShouldBe(ErasureStatus.Closed);
        _requests.Hold(request);

        return request;
    }

    private Task<Result<Guid>> RaiseAsync() =>
        new RaiseOwnErasureRequestHandler(
            _requests,
            new Caller(),
            Settings,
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
