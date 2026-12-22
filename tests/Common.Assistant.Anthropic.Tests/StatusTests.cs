using System.Net;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Common.Assistant.Anthropic.Tests;

/// <summary>
/// Credential status (AI assistant design §8.2): the credential is the SDK's, and the adapter only reports.
/// </summary>
public sealed class StatusTests
{
    private const string Model =
        """{"id":"claude-opus-5-5","type":"model","display_name":"Claude Opus""" +
        """ 5.5","created_at":"2026-08-01T00:00:00Z"}""";

    private static AnthropicProvider Provider(FakeHttp http, TimeProvider time) =>
        new(http.Client(), AnthropicSettings.Default, time);

    [Fact]
    public async Task A_model_the_credential_can_read_is_available_and_names_the_model()
    {
        FakeHttp http = new FakeHttp().Json(Model);

        ProviderStatus status = await Provider(http, TimeProvider.System).StatusAsync(CancellationToken.None);

        status.ShouldBe(new ProviderStatus(true, "claude-opus-5-5", null));
        http.Requests.Single().Uri.AbsolutePath.ShouldBe("/v1/models/claude-opus-5-5");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_credential_the_api_refuses_is_no_credential(HttpStatusCode refusal)
    {
        FakeHttp http = new FakeHttp().Status(refusal);

        ProviderStatus status = await Provider(http, TimeProvider.System).StatusAsync(CancellationToken.None);

        status.ShouldBe(new ProviderStatus(false, "claude-opus-5-5", StatusReason.NoCredential));
    }

    [Fact]
    public async Task A_read_that_cannot_connect_is_unreachable_and_not_a_missing_credential()
    {
        FakeHttp http = new FakeHttp().Fails();
        AnthropicProvider provider = Provider(http, TimeProvider.System);

        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.Unreachable);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_server_error_is_unreachable_and_not_a_missing_credential(HttpStatusCode failure)
    {
        FakeHttp http = new FakeHttp().Status(failure, """{"type":"error","error":{"type":"api_error"}}""");
        AnthropicProvider provider = Provider(http, TimeProvider.System);

        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.Unreachable);
        http.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_model_the_api_does_not_know_tells_the_host_its_type_and_not_its_message()
    {
        FakeHttp http = new FakeHttp().Status(
            HttpStatusCode.NotFound,
            """{"type":"error","error":{"type":"not_found_error","message":"model: claude-opus-5-5"}}""");
        List<string> told = [];
        AnthropicProvider provider = new(http.Client(), AnthropicSettings.Default, TimeProvider.System, told.Add);

        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.Unreachable);

        told.ShouldBe(["AnthropicNotFoundException"]);
    }

    [Fact]
    public async Task A_hook_that_throws_leaves_the_probe_unreachable()
    {
        FakeHttp http = new FakeHttp().Fails();
        AnthropicProvider provider = new(
            http.Client(),
            AnthropicSettings.Default,
            TimeProvider.System,
            _ => throw new InvalidOperationException("The sink is down."));

        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.Unreachable);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_credential_tells_the_host_nothing(HttpStatusCode refusal)
    {
        FakeHttp http = new FakeHttp().Status(refusal);
        List<string> told = [];
        AnthropicProvider provider = new(http.Client(), AnthropicSettings.Default, TimeProvider.System, told.Add);

        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.NoCredential);

        told.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_good_answer_is_trusted_for_minutes_and_a_bad_one_is_asked_again_sooner()
    {
        FakeTimeProvider time = new();
        FakeHttp http = new FakeHttp().Json(Model).Status(HttpStatusCode.Unauthorized).Json(Model);
        AnthropicProvider provider = Provider(http, time);

        (await provider.StatusAsync(CancellationToken.None)).Available.ShouldBeTrue();
        time.Advance(TimeSpan.FromMinutes(4));
        (await provider.StatusAsync(CancellationToken.None)).Available.ShouldBeTrue();
        http.Requests.Count.ShouldBe(1);

        // Past the five minutes it asks again, and a refusal is asked again after thirty seconds.
        time.Advance(TimeSpan.FromMinutes(2));
        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.NoCredential);
        time.Advance(TimeSpan.FromSeconds(20));
        (await provider.StatusAsync(CancellationToken.None)).Reason.ShouldBe(StatusReason.NoCredential);
        http.Requests.Count.ShouldBe(2);

        time.Advance(TimeSpan.FromSeconds(20));
        (await provider.StatusAsync(CancellationToken.None)).Available.ShouldBeTrue();
        http.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Callers_that_arrive_while_a_read_is_out_share_it()
    {
        // The answer is held until all five have asked, so no caller can be answered from the cache instead.
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttp http = new FakeHttp().JsonAfter(release.Task, Model);
        AnthropicProvider provider = Provider(http, TimeProvider.System);

        Task<ProviderStatus>[] calls =
            [.. Enumerable.Range(0, 5).Select(_ => provider.StatusAsync(CancellationToken.None).AsTask())];
        calls.ShouldAllBe(c => !c.IsCompleted);
        release.SetResult();

        (await Task.WhenAll(calls)).ShouldAllBe(s => s.Available);
        http.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_read_that_does_not_answer_is_given_up_on_by_the_host_s_clock()
    {
        FakeTimeProvider time = new();
        FakeHttp http = new FakeHttp().JsonAfter(new TaskCompletionSource().Task, Model);
        Task<ProviderStatus> asked = Provider(http, time).StatusAsync(CancellationToken.None).AsTask();

        time.Advance(TimeSpan.FromSeconds(9));
        asked.IsCompleted.ShouldBeFalse();
        time.Advance(TimeSpan.FromSeconds(1));

        // Real time only ends a broken run: a limit on another clock would leave the read out past it.
        ProviderStatus status = await asked.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        status.Reason.ShouldBe(StatusReason.Unreachable);
    }

    [Fact]
    public async Task The_status_never_carries_the_credential()
    {
        FakeHttp http = new FakeHttp().Json(Model);

        ProviderStatus status = await Provider(http, TimeProvider.System).StatusAsync(CancellationToken.None);

        status.ToString().ShouldNotContain("sk-ant-test");
        Provider(http, TimeProvider.System).Id.ShouldBe("anthropic");
    }
}
