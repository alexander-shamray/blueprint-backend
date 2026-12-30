using System.Diagnostics;
using System.Security.Claims;
using Common.Web;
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
            [
                Probe.Do.FullName,
                Probe.Guarded.FullName,
                Probe.Permitted.FullName,
                Probe.Raw.FullName,
                Probe.Stream.FullName
            ],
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

    [Theory]
    [InlineData(true, InProcessGrpc.InProcessRoute)]
    [InlineData(false, InProcessGrpc.WireRoute)]
    public async Task A_unary_call_is_timed_once_on_the_route_it_took_with_the_status_it_ended_with(
        bool inProcess,
        string route)
    {
        ProbeClient client = _pair.Client(inProcess);

        await client.DoAsync("say");
        await Should.ThrowAsync<RpcException>(async () => await client.DoAsync("rpc"));
        client.Do("say");
        Should.Throw<RpcException>(() => client.Do("rpc"));

        IReadOnlyList<CallCounts.Timed> timed = _pair.Counts.Durations(route, DoMethod);

        timed.Select(call => call.Status)
            .ShouldBe([StatusCode.OK, StatusCode.NotFound, StatusCode.OK, StatusCode.NotFound]);
        timed.ShouldAllBe(call => call.Unit == "s" && call.Seconds > 0 && call.Caller == ProbePair.CallerName);

        // One measurement a call the counter counted, and none on the route it did not take.
        (_pair.Counts.InProcess(DoMethod) + _pair.Counts.Wire(DoMethod)).ShouldBe(timed.Count);
        _pair.Counts.Durations(inProcess ? InProcessGrpc.WireRoute : InProcessGrpc.InProcessRoute, DoMethod)
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task A_call_its_deadline_ended_is_timed_as_its_caller_waited_and_not_as_its_owner_ran()
    {
        TimeSpan allowed = TimeSpan.FromMilliseconds(200);

        await Should.ThrowAsync<RpcException>(async () => await _pair.Client(inProcess: true)
            .DoAsync("wait", new CallOptions(deadline: DateTime.UtcNow.Add(allowed))));

        CallCounts.Timed timed = _pair.Counts.Durations(InProcessGrpc.InProcessRoute, DoMethod).ShouldHaveSingleItem();
        timed.Status.ShouldBe(StatusCode.DeadlineExceeded);
        timed.Seconds.ShouldBeGreaterThan(allowed.TotalSeconds / 2);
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

        // Counted and not timed: the histogram is of the calls that have one reply to wait on.
        _pair.Counts.Durations(InProcessGrpc.WireRoute, Probe.Stream.FullName).ShouldBeEmpty();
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
            // The first call of a process connects and compiles the route, which can outlast the deadline below.
            await _pair.Client(inProcess).DoAsync("say");

            Seen seen = Renewed();
            CallOptions options = new(deadline: DateTime.UtcNow.AddMilliseconds(400));

            Outcome ended = await OutcomeAsync(_pair.Client(inProcess).DoAsync("wait", options));

            ended.Code.ShouldBe(StatusCode.DeadlineExceeded, $"in process: {inProcess}");

            // Over the wire both ends time the call, and the detail is empty when the caller's timer is first.
            string[] details = inProcess ? [string.Empty] : [string.Empty, "Deadline Exceeded"];
            details.ShouldContain(ended.Detail, $"in process: {inProcess}");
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

    /// <summary>ADR-231's cases: the client that calls, the method it calls, the token it would send over the
    /// wire, and the status both routes end the call with.</summary>
    public static TheoryData<string, string, string, StatusCode> Admissions => new()
    {
        { ProbePair.Plain, Guarded, NoToken, StatusCode.Unauthenticated },
        { ProbePair.Own, Guarded, Valid, StatusCode.OK },
        { ProbePair.Own, Permitted, Valid, StatusCode.PermissionDenied },
        { ProbePair.Own, Permitted, Granted, StatusCode.OK },
        { ProbePair.Own, Guarded, "expired", StatusCode.Unauthenticated },
        { ProbePair.Own, Guarded, "another audience", StatusCode.Unauthenticated },
        { ProbePair.Own, Guarded, "another issuer's key", StatusCode.Unauthenticated },
        { ProbePair.Own, Guarded, "longer lived than ADR-040 allows", StatusCode.Unauthenticated },
        { ProbePair.Own, Guarded, "a value that is no token", StatusCode.Unauthenticated },
        { ProbePair.Carrying, Guarded, Valid, StatusCode.OK },
        { ProbePair.Carrying, Permitted, Valid, StatusCode.PermissionDenied },
        { ProbePair.Carrying, Permitted, Granted, StatusCode.OK },
        { ProbePair.Carrying, Guarded, "expired", StatusCode.Unauthenticated },
        { ProbePair.Plain, Open, NoToken, StatusCode.OK },
        { ProbePair.Own, Open, "expired", StatusCode.OK },
        { ProbePair.Own, Open, Valid, StatusCode.OK }
    };

    [Theory]
    [MemberData(nameof(Admissions))]
    public async Task The_owner_admits_or_refuses_a_call_in_process_as_it_does_the_same_call_over_the_wire(
        string client,
        string method,
        string token,
        StatusCode expected)
    {
        Guid subject = Guid.CreateVersion7();
        string azp = client == ProbePair.Carrying ? "web" : ProbePair.OwnClient;
        string presented = Token(token, subject, azp);

        // The token §11.5's handler is handed, and the one ADR-117's handler finds on its caller's request.
        _pair.Tokens.Issue = () => presented;
        _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = Inbound(presented);

        Outcome inProcess = await OutcomeAsync(Call(_pair.Client(inProcess: true, client), method));
        Outcome wire = await OutcomeAsync(Call(_pair.Client(inProcess: false, client), method));

        string name = method == Open ? DoMethod : $"/{Probe.Service}/{method}";
        _pair.Counts.InProcess(name).ShouldBe(1);
        _pair.Counts.Wire(name).ShouldBe(1);
        inProcess.Code.ShouldBe(expected);
        inProcess.ShouldBe(wire);

        if (expected != StatusCode.OK)
            return;

        // The owner's ICurrentUser and its request hold what its own scheme made of the token, or nobody.
        inProcess.Reply.ShouldBe(
            token is Valid or Granted
                ? $"authenticated=True;request=True;subject={subject:D};azp={azp};permission={token == Granted};" +
                  "own=True"
                : "authenticated=False;request=False;subject=;azp=;permission=False;own=True");
    }

    [Fact]
    public async Task A_token_the_owner_refuses_is_evicted_by_the_clients_own_handler_on_both_routes()
    {
        string expired = Token("expired", Guid.CreateVersion7(), ProbePair.OwnClient);
        _pair.Tokens.Issue = () => expired;

        foreach (bool inProcess in new[] { true, false })
        {
            Outcome refused = await OutcomeAsync(_pair.Client(inProcess, ProbePair.Own).GuardedAsync());

            refused.Code.ShouldBe(StatusCode.Unauthenticated, $"in process: {inProcess}");
        }

        _pair.Tokens.Asked.ShouldBe(2);
        _pair.Tokens.Evicted.ShouldBe([expired, expired]);
    }

    [Fact]
    public async Task A_served_call_asks_the_clients_token_source_once_and_evicts_nothing()
    {
        (await _pair.Client(inProcess: true, ProbePair.Own).GuardedAsync()).Value
            .ShouldContain($"subject={_pair.Account:D};azp={ProbePair.OwnClient};");

        _pair.Tokens.Asked.ShouldBe(1);
        _pair.Tokens.Evicted.ShouldBeEmpty();

        // A client with no credential handler asks for none.
        await _pair.Client(inProcess: true, ProbePair.Plain).DoAsync("who");

        _pair.Tokens.Asked.ShouldBe(1);
    }

    [Fact]
    public async Task The_owner_holds_the_principal_its_own_scheme_made_and_not_the_one_its_caller_held()
    {
        Guid subject = Guid.CreateVersion7();
        IHttpContextAccessor accessor = _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>();

        // A calling host whose own principal names somebody else: only the token crosses (ADR-231).
        DefaultHttpContext request = Inbound(Token(Valid, subject, "web"));
        request.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.CreateVersion7().ToString("D"))],
                "Test"));
        accessor.HttpContext = request;

        StringValue who = await _pair.Client(inProcess: true, ProbePair.Carrying).GuardedAsync();

        who.Value.ShouldStartWith($"authenticated=True;request=True;subject={subject:D};azp=web;");

        // The owner's request is its own object in its own scope, and the caller's is still the caller's.
        _pair.Seen.Context.ShouldNotBeNull();
        _pair.Seen.Context.ShouldNotBeSameAs(request);
        _pair.Seen.Context.User.ShouldNotBeSameAs(request.User);
        accessor.HttpContext.ShouldBeSameAs(request);
    }

    [Fact]
    public async Task The_owner_finds_none_of_its_callers_ambient_state_as_a_request_off_the_wire_finds_none()
    {
        // Whatever the caller's context holds, not only the request its accessor names.
        Probe.Ambient.Value = "the caller's";

        (await _pair.Client(inProcess: true).DoAsync("ambient")).Value.ShouldBe("ambient=");
        (await _pair.Client(inProcess: false).DoAsync("ambient")).Value.ShouldBe("ambient=");
        Probe.Ambient.Value.ShouldBe("the caller's");
    }

    [Fact]
    public async Task A_carrying_client_outside_a_request_ends_before_the_owner_as_the_wires_does()
    {
        _pair.Caller.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = null;
        _pair.Seen.Context = null;

        Outcome inProcess = await OutcomeAsync(_pair.Client(inProcess: true, ProbePair.Carrying).GuardedAsync());
        Outcome wire = await OutcomeAsync(_pair.Client(inProcess: false, ProbePair.Carrying).GuardedAsync());

        // ADR-117's handler's own throw, as Grpc.Net.Client words a handler that threw.
        inProcess.Code.ShouldBe(StatusCode.Internal);
        inProcess.Detail.ShouldContain("ADR-117");
        inProcess.ShouldBe(wire);
        _pair.Seen.Context.ShouldBeNull();
    }

    [Fact]
    public async Task A_token_in_a_calls_own_metadata_is_read_where_no_handler_sends_one_and_replaced_where_one_does()
    {
        Guid named = Guid.CreateVersion7();

        foreach (bool inProcess in new[] { true, false })
        {
            CallOptions supplied =
                new(new Metadata { { "authorization", $"Bearer {Token(Valid, named, "cli")}" } });

            StringValue plain = await _pair.Client(inProcess, ProbePair.Plain).GuardedAsync(supplied);
            StringValue own = await _pair.Client(inProcess, ProbePair.Own).GuardedAsync(supplied);

            plain.Value.ShouldContain($"subject={named:D};azp=cli;", customMessage: $"in process: {inProcess}");
            own.Value.ShouldContain($"subject={_pair.Account:D};", customMessage: $"in process: {inProcess}");
        }
    }

    [Fact]
    public async Task The_owners_call_context_and_its_request_show_the_one_token_the_handler_sent_as_the_wire_does()
    {
        string own = Token(Valid, _pair.Account, ProbePair.OwnClient);
        _pair.Tokens.Issue = () => own;
        Metadata supplied = new() { { "authorization", $"Bearer {Token(Valid, Guid.CreateVersion7(), "cli")}" } };

        Outcome inProcess = await OutcomeAsync(
            _pair.Client(inProcess: true, ProbePair.Own).DoAsync("bearer", new CallOptions(supplied)));
        Outcome wire = await OutcomeAsync(
            _pair.Client(inProcess: false, ProbePair.Own).DoAsync("bearer", new CallOptions(supplied)));

        inProcess.Reply.ShouldBe($"context=Bearer {own};request=Bearer {own}");
        inProcess.ShouldBe(wire);

        // The caller's own metadata is the caller's still.
        supplied.Single().Value.ShouldNotContain(own);
    }

    [Fact]
    public async Task A_credential_chain_that_could_not_be_built_is_built_again_at_the_next_call()
    {
        ProbeClient client = _pair.Client(inProcess: true, ProbePair.Flaky);

        _pair.BuildFails.Value = true;
        Outcome failed = await OutcomeAsync(client.GuardedAsync());

        failed.Code.ShouldBe(StatusCode.Internal);
        failed.Detail.ShouldBe("Error starting gRPC call. InvalidOperationException: no handlers today");

        _pair.BuildFails.Value = false;
        (await client.GuardedAsync()).Value.ShouldContain($"subject={_pair.Account:D};");

        _pair.Counts.InProcess(Probe.Guarded.FullName).ShouldBe(2);
        _pair.Counts.Wire(Probe.Guarded.FullName).ShouldBe(0);
    }

    [Fact]
    public async Task A_clients_other_handlers_are_disposed_once_read_and_its_credential_handlers_with_the_host()
    {
        ProbeClient client = _pair.Client(inProcess: true, ProbePair.Tracked);

        await client.DoAsync("say");
        await client.DoAsync("say");

        // Built once for both calls: the unmarked handler gone at once, the marked one kept.
        _pair.Lifetimes.ShouldBe(["built unmarked", "built marked", "disposed unmarked"]);

        _pair.Grpc.Dispose();

        _pair.Lifetimes.ShouldBe(["built unmarked", "built marked", "disposed unmarked", "disposed marked"]);
    }

    [Fact]
    public async Task The_callers_trace_is_the_owners()
    {
        using Activity trace = new Activity("caller").Start();

        (await _pair.Client(inProcess: true).DoAsync("trace")).Value.ShouldBe(trace.TraceId.ToString());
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

    private const string Guarded = "Guarded";
    private const string Permitted = "Permitted";

    /// <summary><see cref="Probe.Do"/>, which <c>[AllowAnonymous]</c> opens under the class's attribute.</summary>
    private const string Open = "Do";

    private const string NoToken = "none";
    private const string Valid = "valid";
    private const string Granted = "valid, with the permission";

    private static AsyncUnaryCall<StringValue> Call(ProbeClient client, string method) =>
        method switch
        {
            Guarded => client.GuardedAsync(),
            Permitted => client.PermittedAsync(),
            _ => client.DoAsync("who")
        };

    // Each made a call, so nothing here is a credential a scan could find or a clock could outlive.
    private string Token(string kind, Guid subject, string client)
    {
        using TestIssuer another = new();

        return kind switch
        {
            NoToken => string.Empty,
            Valid => _pair.Issuer.Token(subject, client),
            Granted => _pair.Issuer.Token(subject, client, [ProbeService.Permission]),
            "expired" => _pair.Issuer.Token(subject, client, expiresIn: TimeSpan.FromMinutes(-5)),
            "another audience" => _pair.Issuer.Token(subject, client, audience: "another-api"),
            "another issuer's key" => another.Token(subject, client),
            "longer lived than ADR-040 allows" => _pair.Issuer.Token(
                subject,
                client,
                expiresIn: AuthenticationExtensions.RevocationBound + TimeSpan.FromMinutes(5)),
            _ => "not-a-token"
        };
    }

    /// <summary>The request a calling host is serving, with the token its caller sent it.</summary>
    private static DefaultHttpContext Inbound(string token)
    {
        DefaultHttpContext request = new();
        if (token.Length > 0)
            request.Request.Headers.Authorization = $"Bearer {token}";

        return request;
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
