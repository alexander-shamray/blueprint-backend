using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>Which causes inside the client's own pipeline read as an upstream that is down (§9.7).</summary>
public sealed class UpstreamExceptionHandlerTests
{
    public static TheoryData<Exception> WhatThePipelineEndsWith() =>
    [
        new HttpRequestException("refused"),
        new TimeoutRejectedException("late"),
        new BrokenCircuitException("open"),
        new RateLimiterRejectedException("full")
    ];

    [Theory]
    [MemberData(nameof(WhatThePipelineEndsWith))]
    public async Task A_call_the_pipeline_gave_up_is_a_503(Exception cause)
    {
        DefaultHttpContext context = new();

        (await HandledAsync(context, cause)).ShouldBeTrue();

        context.Response.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task Any_other_cause_is_left_unhandled_so_it_is_logged_as_a_500()
    {
        (await HandledAsync(new DefaultHttpContext(), new InvalidOperationException("a defect"))).ShouldBeFalse();
    }

    private static ValueTask<bool> HandledAsync(HttpContext context, Exception cause) =>
        new UpstreamExceptionHandler(new NoBody()).TryHandleAsync(
            context,
            new RpcException(new Status(StatusCode.Internal, "Error starting gRPC call.", cause)),
            TestContext.Current.CancellationToken);

    private sealed class NoBody : IProblemDetailsService
    {
        public ValueTask WriteAsync(ProblemDetailsContext context) => ValueTask.CompletedTask;

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context) => ValueTask.FromResult(true);
    }
}
