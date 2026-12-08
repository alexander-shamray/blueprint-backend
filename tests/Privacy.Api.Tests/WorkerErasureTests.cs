using System.Net;
using System.Net.Http.Json;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Outbox;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Privacy.Application.ErasureRequests.GetErasureRequest;
using Privacy.Infrastructure.Messaging;
using Privacy.TestSupport;
using Shouldly;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>A worker's data asked for on a real broker and database, by a deployment that names its holders
/// (ADR-276).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class WorkerErasureTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Route = "/v1/privacy/erasure-requests";

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Limit = TimeSpan.FromDays(2_000);

    private static readonly Guid Subject = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private WebApplicationFactory<Program> _privacy = null!;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _privacy = fixture.Factory.WithWebHostBuilder(b => b
            .UseSetting("Privacy:WorkerResponders:0", "payroll")
            .UseSetting("Privacy:WorkerRetentionLimit", Limit.ToString()));
    }

    public ValueTask DisposeAsync() => _privacy.DisposeAsync();

    [Fact]
    public async Task A_request_about_a_worker_waits_for_the_workers_holders_and_stages_their_event()
    {
        Guid request = await RaiseAsync("Worker");

        (await fixture.OutboxAsync()).ShouldHaveSingleItem()
            .MessageType.ShouldContain(nameof(WorkerPersonalDataDeleteRequested));
        ErasureRequestView view = await ViewAsync(request);
        view.SubjectKind.ShouldBe("Worker");
        view.Responders.ShouldBe(["payroll"]);
        view.MayRetainUntil.ShouldBe(view.RaisedAt + Limit);
    }

    [Fact]
    public async Task One_person_has_a_request_of_each_kind_and_each_asked_again_returns_its_own()
    {
        Guid worker = await RaiseAsync("Worker");
        Guid customer = await RaiseAsync(kind: null);

        customer.ShouldNotBe(worker);
        (await RaiseAsync("Worker")).ShouldBe(worker);
        (await RaiseAsync("Customer")).ShouldBe(customer);
        (await fixture.OutboxAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_answer_that_keeps_a_record_within_the_limit_closes_the_request_and_shows_until_when()
    {
        Guid request = await RaiseAsync("Worker");
        DateTimeOffset until = (await ViewAsync(request)).RaisedAt.AddDays(1_999);

        await AnswerAsync(request, until);

        await EventuallyAsync(async () => (await ViewAsync(request)).Status == "Closed");
        (await ViewAsync(request)).Answers.ShouldHaveSingleItem().RetainedUntil.ShouldBe(until);
    }

    [Fact]
    public async Task An_answer_that_keeps_a_record_past_the_limit_is_shown_and_leaves_the_holder_missing()
    {
        Guid request = await RaiseAsync("Worker");

        await AnswerAsync(request, (await ViewAsync(request)).MayRetainUntil!.Value.AddDays(1));

        await EventuallyAsync(async () => (await ViewAsync(request)).Answers.Count == 1);
        ErasureRequestView view = await ViewAsync(request);
        view.Answers[0].Counted.ShouldBeFalse();
        view.Missing.ShouldBe(["payroll"]);
        view.Status.ShouldBe("Open");
    }

    [Fact]
    public async Task A_deployment_that_names_no_holder_of_a_workers_data_answers_422_and_raises_nothing()
    {
        HttpResponseMessage response = await PostAsync(fixture.Factory, "Worker");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain("erasure_request.no_holder_for_kind");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM privacy.ErasureRequests")).ShouldBe(0);
    }

    [Fact]
    public async Task A_kind_the_service_does_not_know_is_a_400()
    {
        (await PostAsync(_privacy, "Supplier")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<Guid> RaiseAsync(string? kind)
    {
        HttpResponseMessage response = await PostAsync(_privacy, kind);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
    }

    private static Task<HttpResponseMessage> PostAsync(WebApplicationFactory<Program> host, string? kind) =>
        SendAsync(
            host,
            new HttpRequestMessage(HttpMethod.Post, Route)
            {
                Content = JsonContent.Create(
                    kind is null
                        ? new { subjectId = Subject }
                        : new { subjectId = Subject, subjectKind = kind } as object)
            });

    private async Task<ErasureRequestView> ViewAsync(Guid request)
    {
        HttpResponseMessage response = await SendAsync(
            _privacy,
            new HttpRequestMessage(HttpMethod.Get, $"{Route}/{request}"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<ErasureRequestView>(TestContext.Current.CancellationToken))!;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        WebApplicationFactory<Program> host,
        HttpRequestMessage message)
    {
        using HttpClient client = host.CreateClient();
        using (message)
        {
            message.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
            message.Headers.Add(TestAuthHandler.PermissionsHeader, PrivacyPermissions.Erase);

            return await client.SendAsync(message, TestContext.Current.CancellationToken);
        }
    }

    private async Task AnswerAsync(Guid request, DateTimeOffset retainedUntil)
    {
        ISendEndpoint endpoint = await _privacy.Services
            .GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{DependencyInjection.CompletionsQueue}"));

        await endpoint.Send(
            new PersonalDataDeleteCompleted(request, "payroll", 2) { RetainedUntil = retainedUntil },
            TestContext.Current.CancellationToken);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> holds)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        while (!await holds())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"Not within {DeliveryBudget}.");

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }
    }
}
