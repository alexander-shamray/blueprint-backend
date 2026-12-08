using System.Net;
using System.Net.Http.Json;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Outbox;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Privacy.Infrastructure.Messaging;
using Privacy.Infrastructure.Observability;
using Privacy.Infrastructure.Sweep;
using Privacy.TestSupport;
using Shouldly;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>A holder outside the platform, on the broker account the shipped example declares (ADR-273).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutsideResponderTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Route = "/v1/privacy/erasure-requests";
    private const string Responder = "loyalty";

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private static readonly Guid Subject = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static readonly string[] Holders = ["ordering", "payments", "shipping", "notifications", "bff"];

    private Uri _broker = null!;
    private WebApplicationFactory<Program> _privacy = null!;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _broker = await fixture.ImportBrokerAccountAsync("outside-responder.json");
        _privacy = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting($"Privacy:Responders:{Holders.Length}", Responder));
    }

    public ValueTask DisposeAsync() => _privacy.DisposeAsync();

    [Fact]
    public async Task It_hears_the_request_and_its_answer_is_the_one_that_closes_it()
    {
        IBusControl responder = await StartResponderAsync(AnswerAsync);
        try
        {
            Guid request = await RaiseAsync();
            foreach (string holder in Holders)
                await AnswerAsPrivacyAsync(request, holder);

            await DispatchAsync();

            await EventuallyAsync(async () => await StatusAsync(request) == "Closed", "the last answer closes it");
            (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM privacy.ErasureCompletions
                WHERE RequestId = {0}
                    AND Responder = 'loyalty'
                    AND Counted = 1
                """,
                request)).ShouldBe(1);
        }
        finally
        {
            await StopResponderAsync(responder);
        }
    }

    [Fact]
    public async Task Its_failed_erasure_publishes_a_fault()
    {
        TaskCompletionSource<Guid> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IBusControl responder = await StartResponderAsync(
            _ => throw new InvalidOperationException("The holder's database is down."),
            faulted);
        try
        {
            Guid request = await RaiseAsync();
            await DispatchAsync();

            (await faulted.Task.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken)).ShouldBe(request);
        }
        finally
        {
            await StopResponderAsync(responder);
        }
    }

    [Fact]
    public async Task Absent_it_leaves_the_request_overdue_in_its_name_and_a_reissue_reaches_it()
    {
        Guid request = await RaiseAsync();
        await DispatchAsync();
        foreach (string holder in Holders)
            await AnswerAsPrivacyAsync(request, holder);

        await EventuallyAsync(async () => await AnswersAsync(request) == Holders.Length, "the platform's own answered");
        (await StatusAsync(request)).ShouldBe("Open", "silence is not success");
        await fixture.ExecuteAsync(
            "UPDATE privacy.ErasureRequests SET DueAt = DATEADD(minute, -5, SYSDATETIMEOFFSET()) WHERE RequestId = {0}",
            request);
        await _privacy.Services
            .GetRequiredService<OverdueSweepService>()
            .RunOnceAsync(TestContext.Current.CancellationToken);

        (await StatusAsync(request)).ShouldBe("Overdue");
        _privacy.Services
            .GetRequiredService<IErasureStats>()
            .OverdueMissingByResponder()
            .ShouldBe(new Dictionary<string, int> { [Responder] = 1 });

        IBusControl responder = await StartResponderAsync(AnswerAsync);
        try
        {
            await ReissueAsync(request);
            await DispatchAsync();

            await EventuallyAsync(async () => await StatusAsync(request) == "Closed", "the reissue reached it");
        }
        finally
        {
            await StopResponderAsync(responder);
        }
    }

    private static async Task AnswerAsync(ConsumeContext<PersonalDataDeleteRequested> context)
    {
        ISendEndpoint privacy = await context.GetSendEndpoint(new Uri("exchange:privacy-completions"));
        await privacy.Send(new PersonalDataDeleteCompleted(context.Message.RequestId, Responder, 1));
    }

    // AutoDelete, so the responder a case stopped is absent from the next, its queue and bindings with it.
    private async Task<IBusControl> StartResponderAsync(
        MessageHandler<PersonalDataDeleteRequested> erase,
        TaskCompletionSource<Guid>? faulted = null)
    {
        IBusControl bus = Bus.Factory.CreateUsingRabbitMq(cfg =>
        {
            cfg.Host(_broker);
            cfg.ReceiveEndpoint(
                $"{Responder}-privacy",
                e =>
                {
                    e.AutoDelete = true;
                    e.Handler(erase);
                    e.Handler<PersonalDataDeleteClosed>(_ => Task.CompletedTask);
                });

            if (faulted is null)
                return;

            cfg.ReceiveEndpoint(
                $"{Responder}-faults",
                e =>
                {
                    e.AutoDelete = true;
                    e.Handler<Fault<PersonalDataDeleteRequested>>(context =>
                    {
                        faulted.TrySetResult(context.Message.Message.RequestId);
                        return Task.CompletedTask;
                    });
                });
        });

        // A refused declare is retried for ever, and a cancelled start stops the bus with no limit of its own (#2555).
        using CancellationTokenSource bounded =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bounded.CancelAfter(DeliveryBudget);
        await bus.StartAsync(bounded.Token).WaitAsync(DeliveryBudget * 2, TestContext.Current.CancellationToken);

        return bus;
    }

    // Abandoned at the budget: a send the broker refuses holds its handler open, and a stop waits for the handler.
    private static async Task StopResponderAsync(IBusControl responder) =>
        await Task.WhenAny(
            responder.StopAsync(CancellationToken.None),
            Task.Delay(DeliveryBudget, CancellationToken.None));

    private async Task AnswerAsPrivacyAsync(Guid request, string holder)
    {
        ISendEndpoint endpoint = await _privacy.Services
            .GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{DependencyInjection.CompletionsQueue}"));

        await endpoint.Send(
            new PersonalDataDeleteCompleted(request, holder, 1),
            TestContext.Current.CancellationToken);
    }

    private Task<int> DispatchAsync() =>
        _privacy.Services
            .GetRequiredService<OutboxDispatcher>()
            .ProcessBatchAsync(TestContext.Current.CancellationToken);

    private async Task<Guid> RaiseAsync()
    {
        HttpResponseMessage response = await PostAsync(Route, new { subjectId = Subject });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken);
    }

    private async Task ReissueAsync(Guid request)
    {
        HttpResponseMessage response = await PostAsync(
            $"{Route}/{request}/reissue",
            new { commandId = Guid.CreateVersion7() });
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body)
    {
        using HttpClient client = _privacy.CreateClient();
        using HttpRequestMessage message = new(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        message.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        message.Headers.Add(TestAuthHandler.PermissionsHeader, PrivacyPermissions.Erase);

        return await client.SendAsync(message, TestContext.Current.CancellationToken);
    }

    private Task<string> StatusAsync(Guid request) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM privacy.ErasureRequests WHERE RequestId = {0}",
            request);

    private Task<int> AnswersAsync(Guid request) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM privacy.ErasureCompletions WHERE RequestId = {0}",
            request);

    private static async Task EventuallyAsync(Func<Task<bool>> holds, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        while (!await holds())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"Not within {DeliveryBudget}: {because}.");

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }
    }
}
