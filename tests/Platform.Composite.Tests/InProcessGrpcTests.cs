using System.Diagnostics;
using System.Security.Claims;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>ADR-227's routing over two hosts of this suite's own, each ending compared with the wire's.</summary>
public sealed class InProcessGrpcTests : IAsyncLifetime
{
    private static readonly string DoMethod = Probe.Do.FullName;

    private ProbePair _pair = null!;

    public async ValueTask InitializeAsync() => _pair = await ProbePair.StartAsync();

    public ValueTask DisposeAsync() => _pair.DisposeAsync();

    [Fact]
    public void What_a_host_maps_is_read_from_its_endpoints_with_its_owner_and_its_class()
    {
        _pair.Grpc.Methods.Keys.ShouldBe(
            [Probe.Do.FullName, Probe.Raw.FullName, Probe.Stream.FullName],
            ignoreOrder: true);

        InProcessMethod mapped = _pair.Grpc.Methods[DoMethod];
        mapped.Host.ShouldBe(ProbePair.OwnerName);
        mapped.ServiceType.ShouldBe(typeof(ProbeService));
        mapped.Answerable.ShouldBeTrue();

        _pair.Grpc.Methods[Probe.Stream.FullName].Answerable.ShouldBeFalse("only a unary method is answered");
    }

    [Fact]
    public async Task Two_hosts_that_map_one_method_are_refused_by_name()
    {
        await using ProbePair other = await ProbePair.StartAsync(started: false);

        InvalidOperationException refused = Should.Throw<InvalidOperationException>(
            () => _pair.Grpc.Map([new("first", _pair.Owner), new("second", other.Owner)]));

        refused.Message.ShouldContain("'first' and 'second'");
        refused.Message.ShouldContain(Probe.Service);
    }

    [Fact]
    public void A_key_that_is_neither_true_nor_false_is_refused_at_build()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [InProcessGrpc.EnabledKey] = "flase" })
            .Build();

        Should.Throw<InvalidOperationException>(() => new InProcessGrpc(configuration))
            .Message.ShouldContain(InProcessGrpc.EnabledKey);
    }

    [Fact]
    public async Task A_mapped_call_is_answered_in_process_and_counted_and_over_the_wire_when_the_key_is_false()
    {
        Outcome inProcess = await OutcomeAsync(_pair.Client(inProcess: true).DoAsync("say", Headers()));

        _pair.Counts.InProcess(DoMethod).ShouldBe(1);
        _pair.Counts.Wire(DoMethod).ShouldBe(0);

        Outcome wire = await OutcomeAsync(_pair.Client(inProcess: false).DoAsync("say", Headers()));

        _pair.Counts.InProcess(DoMethod).ShouldBe(1);
        _pair.Counts.Wire(DoMethod).ShouldBe(1);

        // The owner's interceptors in the order the wire runs them, its scope, the caller's header and no deadline.
        inProcess.Reply.ShouldBe(
            $"trail=global>first>second;header=asked;method={DoMethod};unbounded=True;path={DoMethod};services=True");
        inProcess.ShouldBe(wire);
    }

    [Fact]
    public async Task A_client_made_by_name_and_one_injected_are_both_answered_in_process()
    {
        _pair.Configuration[InProcessGrpc.EnabledKey] = null;

        await using AsyncServiceScope scope = _pair.Caller.Services.CreateAsyncScope();
        ProbeClient injected = scope.ServiceProvider.GetRequiredService<ProbeClient>();
        ProbeClient named = scope.ServiceProvider.GetRequiredService<GrpcClientFactory>()
            .CreateClient<ProbeClient>(ProbePair.Plain);

        (await injected.DoAsync("say")).Value.ShouldStartWith("trail=");
        (await named.DoAsync("say")).Value.ShouldStartWith("trail=");
        named.Do("say").Value.ShouldStartWith("trail=");

        _pair.Counts.InProcess(DoMethod).ShouldBe(3);
        _pair.Counts.Wire(DoMethod).ShouldBe(0);
    }

    [Fact]
    public async Task A_method_no_host_in_the_process_maps_goes_over_the_wire()
    {
        RpcException unmapped = await Should.ThrowAsync<RpcException>(
            async () => await _pair.Client(inProcess: true).AbsentAsync());

        // The answer of the server the address reaches, which is the only one there is to give it.
        unmapped.StatusCode.ShouldBe(StatusCode.Unimplemented);
        _pair.Counts.Wire(Probe.Absent.FullName).ShouldBe(1);
        _pair.Counts.InProcess(Probe.Absent.FullName).ShouldBe(0);
    }

    [Fact]
    public async Task A_streaming_method_the_process_maps_goes_over_the_wire()
    {
        using AsyncServerStreamingCall<StringValue> call = _pair.Client(inProcess: true).Stream("one");

        (await call.ResponseStream.MoveNext(TestContext.Current.CancellationToken)).ShouldBeTrue();
        call.ResponseStream.Current.Value.ShouldBe("one");

        _pair.Counts.Wire(Probe.Stream.FullName).ShouldBe(1);
        _pair.Counts.InProcess(Probe.Stream.FullName).ShouldBe(0);
    }

    [Fact]
    public async Task A_caller_whose_message_type_is_its_own_copy_is_answered_through_both_marshallers()
    {
        (await _pair.Client(inProcess: true).RawAsync("copy")).Value.ShouldBe("copy!");

        _pair.Counts.InProcess(Probe.Raw.FullName).ShouldBe(1);
    }

    [Fact]
    public async Task The_owner_is_handed_a_message_of_its_own_as_the_wire_hands_it()
    {
        StringValue request = new() { Value = "mutate" };

        (await _pair.Client(inProcess: true).DoAsync(request)).Value.ShouldBe("mutated");

        request.Value.ShouldBe("mutate");
    }

    [Theory]
    [InlineData("throw", StatusCode.Unknown)]
    [InlineData("rpc", StatusCode.NotFound)]
    [InlineData("status", StatusCode.FailedPrecondition)]
    [InlineData("null", StatusCode.Cancelled)]
    [InlineData("invalid", StatusCode.InvalidArgument)]
    [InlineData("unknown-verb", StatusCode.Unimplemented)]
    public async Task What_the_owner_ends_a_call_with_reaches_the_caller_as_the_wire_carries_it(
        string verb,
        StatusCode expected)
    {
        Outcome inProcess = await OutcomeAsync(_pair.Client(inProcess: true).DoAsync(verb));
        Outcome wire = await OutcomeAsync(_pair.Client(inProcess: false).DoAsync(verb));

        _pair.Counts.InProcess(DoMethod).ShouldBe(1);
        inProcess.Code.ShouldBe(expected);
        inProcess.ShouldBe(wire);
    }

    [Fact]
    public async Task An_unhandled_exception_is_described_only_where_the_owner_enabled_detailed_errors()
    {
        await using ProbePair detailed = await ProbePair.StartAsync(detailedErrors: true);

        Outcome inProcess = await OutcomeAsync(detailed.Client(inProcess: true).DoAsync("throw"));
        Outcome wire = await OutcomeAsync(detailed.Client(inProcess: false).DoAsync("throw"));

        inProcess.Detail.ShouldContain("InvalidOperationException: boom ArgumentException: inner");
        inProcess.ShouldBe(wire);

        (await OutcomeAsync(_pair.Client(inProcess: true).DoAsync("throw"))).Detail.ShouldNotContain("boom");
    }

    [Fact]
    public async Task The_trailers_of_a_thrown_status_and_the_headers_of_a_reply_reach_the_caller()
    {
        foreach (bool inProcess in new[] { true, false })
        {
            using AsyncUnaryCall<StringValue> call = _pair.Client(inProcess).DoAsync("headers");

            (await call.ResponseHeadersAsync).GetValue(ProbeService.Header).ShouldBe("early");
            (await call).Value.ShouldBe("sent");
            call.GetStatus().StatusCode.ShouldBe(StatusCode.OK);
            call.GetTrailers().GetValue(ProbeService.Trailer).ShouldBe("late");

            using AsyncUnaryCall<StringValue> thrown = _pair.Client(inProcess).DoAsync("rpc");
            RpcException refused = await Should.ThrowAsync<RpcException>(async () => await thrown);

            refused.Trailers.GetValue(ProbeService.Trailer).ShouldBe("gone");
            thrown.GetStatus().StatusCode.ShouldBe(StatusCode.NotFound);
            thrown.GetTrailers().GetValue(ProbeService.Trailer).ShouldBe("gone");
        }
    }

    [Fact]
    public async Task A_call_that_is_not_over_has_no_status_and_no_trailers()
    {
        foreach (bool inProcess in new[] { true, false })
        {
            using AsyncUnaryCall<StringValue> call = _pair.Client(inProcess).DoAsync("wait");

            Should.Throw<InvalidOperationException>(() => call.GetStatus());
            Should.Throw<InvalidOperationException>(() => call.GetTrailers());
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_callers_cancellation_ends_the_call_as_cancelled_and_stops_the_owner()
    {
        Outcome wire = await CancelledAsync(inProcess: false);
        Outcome inProcess = await CancelledAsync(inProcess: true);

        inProcess.Code.ShouldBe(StatusCode.Cancelled);
        inProcess.ShouldBe(wire);
    }

    [Fact]
    public async Task A_deadline_ends_the_call_as_exceeded_and_stops_the_owner()
    {
        foreach (bool inProcess in new[] { false, true })
        {
            Seen seen = Renewed();
            CallOptions options = new(deadline: DateTime.UtcNow.AddMilliseconds(400));

            Outcome ended = await OutcomeAsync(_pair.Client(inProcess).DoAsync("wait", options));

            ended.Code.ShouldBe(StatusCode.DeadlineExceeded, $"in process: {inProcess}");
            ended.Detail.ShouldBe(string.Empty, $"in process: {inProcess}");
            await seen.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_deadline_already_past_never_reaches_the_owner()
    {
        foreach (bool inProcess in new[] { false, true })
        {
            _pair.Seen.Context = null;
            CallOptions options = new(deadline: DateTime.UtcNow.AddSeconds(-1));

            Outcome ended = await OutcomeAsync(_pair.Client(inProcess).DoAsync("say", options));

            ended.Code.ShouldBe(StatusCode.DeadlineExceeded, $"in process: {inProcess}");
            _pair.Seen.Context.ShouldBeNull($"in process: {inProcess}");
        }
    }

    [Fact]
    public async Task A_call_the_caller_lets_go_of_is_cancelled_as_the_wires_is()
    {
        Outcome[] ended = new Outcome[2];
        foreach (bool inProcess in new[] { false, true })
        {
            Seen seen = Renewed();
            AsyncUnaryCall<StringValue> call = _pair.Client(inProcess).DoAsync("wait");
            await seen.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            call.Dispose();

            ended[inProcess ? 1 : 0] = await OutcomeAsync(call);
            await seen.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        ended[1].Code.ShouldBe(StatusCode.Cancelled);
        ended[1].ShouldBe(ended[0]);
    }

    [Fact]
    public async Task An_owner_that_is_not_running_is_unavailable_as_a_refused_connection_is()
    {
        await using ProbePair stopped = await ProbePair.StartAsync(started: false);

        Outcome inProcess = await OutcomeAsync(stopped.Client(inProcess: true).DoAsync("say"));
        Outcome wire = await OutcomeAsync(stopped.Client(inProcess: false).DoAsync("say"));

        stopped.Counts.InProcess(DoMethod).ShouldBe(1);
        inProcess.Code.ShouldBe(StatusCode.Unavailable);
        wire.Code.ShouldBe(StatusCode.Unavailable);
    }

    [Fact]
    public async Task A_client_not_registered_as_carrying_its_caller_reaches_the_owner_anonymous()
    {
        HttpContext request = Authenticated(out _);
        IHttpContextAccessor accessor = _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = request;

        StringValue who = await _pair.Client(inProcess: true, ProbePair.Plain).DoAsync("who");
        Outcome subject = await OutcomeAsync(_pair.Client(inProcess: true, ProbePair.Plain).DoAsync("subject"));

        who.Value.ShouldStartWith("authenticated=False;request=False;subject=;azp=;own=True;");

        // ICurrentUser.Id's throw, which is the wire's text for a handler that threw: loud, and closed.
        subject.Code.ShouldBe(StatusCode.Unknown);
        subject.Detail.ShouldBe("Exception was thrown by handler.");
        _pair.Counts.InProcess(DoMethod).ShouldBe(2);
    }

    [Fact]
    public async Task A_client_registered_as_carrying_its_caller_gives_the_owner_the_callers_principal()
    {
        HttpContext request = Authenticated(out Guid subject);
        IHttpContextAccessor accessor = _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = request;
        using Activity trace = new Activity("caller").Start();

        StringValue who = await _pair.Client(inProcess: true, ProbePair.Carrying).DoAsync("who");

        who.Value.ShouldBe(
            $"authenticated=True;request=True;subject={subject:D};azp=web;own=True;trace={trace.TraceId}");

        // The owner's request is its own object in its own scope, and the caller's is still the caller's.
        _pair.Seen.Context.ShouldNotBeNull();
        _pair.Seen.Context.ShouldNotBeSameAs(request);
        _pair.Seen.Context.User.ShouldBeSameAs(request.User);
        accessor.HttpContext.ShouldBeSameAs(request);
    }

    [Fact]
    public async Task A_carrying_client_outside_a_request_reaches_the_owner_anonymous()
    {
        _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = null;

        StringValue who = await _pair.Client(inProcess: true, ProbePair.Carrying).DoAsync("who");

        who.Value.ShouldStartWith("authenticated=False;request=False;subject=;azp=;own=True;");
    }

    private async Task<Outcome> CancelledAsync(bool inProcess)
    {
        Seen seen = Renewed();
        using CancellationTokenSource cancel = new();

        using AsyncUnaryCall<StringValue> call =
            _pair.Client(inProcess).DoAsync("wait", new CallOptions(cancellationToken: cancel.Token));
        await seen.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await cancel.CancelAsync();
        Outcome ended = await OutcomeAsync(call);
        await seen.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        return ended;
    }

    private Seen Renewed()
    {
        Seen seen = _pair.Seen;
        seen.Waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        seen.Stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        return seen;
    }

    private static CallOptions Headers() => new(new Metadata { { ProbeService.Header, "asked" } });

    private static DefaultHttpContext Authenticated(out Guid subject)
    {
        subject = Guid.CreateVersion7();
        Claim[] claims = [new(ClaimTypes.NameIdentifier, subject.ToString("D")), new("azp", "web")];

        return new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) };
    }

    private static async Task<Outcome> OutcomeAsync(AsyncUnaryCall<StringValue> call)
    {
        try
        {
            StringValue reply = await call;

            Status status = call.GetStatus();

            return new Outcome(reply.Value, status.StatusCode, status.Detail, Ours(call.GetTrailers()));
        }
        catch (RpcException ended)
        {
            call.GetStatus().StatusCode.ShouldBe(ended.StatusCode);

            return new Outcome(null, ended.StatusCode, ended.Status.Detail, Ours(ended.Trailers));
        }
    }

    // The service's own trailers; the wire adds the response's headers to a call that failed before a message.
    private static string Ours(Metadata trailers) =>
        string.Join(
            ';',
            trailers.Where(entry => entry.Key == ProbeService.Trailer).Select(entry => $"{entry.Key}={entry.Value}"));

    private sealed record Outcome(string? Reply, StatusCode Code, string Detail, string Trailers);
}
