using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Common.Infrastructure.Outbox;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payments.Api.Endpoints;
using Payments.Application.Provider;
using Payments.Domain.Notifications;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using Xunit;
using ProviderRegistration = Payments.Infrastructure.Provider.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>ADR-241's ingress through its route, on a real engine: what a channel's report does, and to whom.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed partial class NotificationEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Secret = PaymentsApiFactory.LocalNotificationSecret;
    private const string Channel = PaymentsApiFactory.Channel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_signed_notification_authorises_the_pending_intent_and_publishes_once()
    {
        Guid order = await SeedPendingAsync("psp_n1");

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n1", ProviderNotification.Authorised)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        (await ColumnAsync(order, "ActionValue")).ShouldBeNull("the action leaves with the pending status");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Applied);
    }

    [Fact]
    public async Task A_declined_notification_declines_it_with_the_reason()
    {
        Guid order = await SeedPendingAsync("psp_n2");

        (await PostAsync(
                NotificationSigner.Body(
                    "evt_1",
                    "psp_n2",
                    ProviderNotification.Declined,
                    extra: "\"reason\":\"insufficient_funds\"")))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Declined");
        (await ColumnAsync(order, "DeclineReason")).ShouldBe("insufficient_funds");
        (await StagedAsync("PaymentDeclined")).ShouldBe(1);
    }

    [Fact]
    public async Task The_same_event_twice_is_taken_twice_and_applied_once()
    {
        await SeedPendingAsync("psp_n3");
        string body = NotificationSigner.Body("evt_1", "psp_n3", ProviderNotification.Authorised);

        (await PostAsync(body)).ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(body)).ShouldBe(HttpStatusCode.NoContent);

        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.PaymentNotifications")).ShouldBe(1);
    }

    [Fact]
    public async Task A_payment_reported_for_a_cancelled_intent_stages_the_event_ordering_reviews()
    {
        Guid order = await SeedPendingAsync("psp_n4", status: "Cancelled");

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n4", ProviderNotification.Authorised)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Cancelled");
        (await StagedAsync("PaymentReportedAfterCancellation")).ShouldBe(1);
        (await StagedAsync("PaymentAuthorised")).ShouldBe(0);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Late);

        // ADR-255: no provider is called here; the check owed from now is what returns the money.
        (await ColumnAsync(order, "NextCheckAt")).ShouldNotBeNull();
        (await ColumnAsync(order, "PaidAfterCancellationReturnedAt")).ShouldBeNull();
    }

    [Fact]
    public async Task A_capture_after_the_cancellation_voided_the_authorisation_stages_the_event_ordering_reviews()
    {
        Guid order = await SeedPendingAsync("psp_n8", status: "Authorised", cancelled: true);

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n8", ProviderNotification.Captured)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        (await StagedAsync("PaymentReportedAfterCancellation")).ShouldBe(1);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Late);
    }

    [Fact]
    public async Task A_capture_reported_for_an_authorised_payment_moves_it_and_stages_PaymentCaptured_once()
    {
        // ADR-257: a capture the provider made is the fact, whoever asked for it; the resend is a repeat.
        Guid order = await SeedPendingAsync("psp_n10", status: "Authorised");

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n10", ProviderNotification.Captured, 4000)))
            .ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(NotificationSigner.Body("evt_2", "psp_n10", ProviderNotification.Captured, 4000)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await ColumnAsync(order, "CONVERT(varchar(30), CapturedAmount)")).ShouldBe("40.0000");
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Applied);
        (await OutcomeAsync("evt_2")).ShouldBe(NotificationOutcomes.Repeat);
    }

    [Fact]
    public async Task A_capture_reported_for_a_pending_payment_stages_its_verdict_and_its_capture_once()
    {
        Guid order = await SeedPendingAsync("psp_n12");

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n12", ProviderNotification.Captured)))
            .ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(NotificationSigner.Body("evt_2", "psp_n12", ProviderNotification.Captured)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Captured");
        (await StagedAsync("PaymentAuthorised")).ShouldBe(1);
        (await StagedAsync("PaymentCaptured")).ShouldBe(1);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Applied);
        (await OutcomeAsync("evt_2")).ShouldBe(NotificationOutcomes.Repeat);
    }

    [Fact]
    public async Task A_capture_reported_for_more_than_was_held_moves_nothing()
    {
        Guid order = await SeedPendingAsync("psp_n11", status: "Authorised");

        (await PostAsync(NotificationSigner.Body("evt_1", "psp_n11", ProviderNotification.Captured, 4211)))
            .ShouldBe(HttpStatusCode.NoContent);

        (await ColumnAsync(order, "Status")).ShouldBe("Authorised");
        (await StagedAsync("PaymentCaptured")).ShouldBe(0);
        (await OutcomeAsync("evt_1")).ShouldBe(NotificationOutcomes.Mismatch);
    }

    [Fact]
    public async Task Every_refusal_answers_401_alike_and_writes_nothing()
    {
        await SeedPendingAsync("psp_n5");
        string body = NotificationSigner.Body("evt_1", "psp_n5", ProviderNotification.Authorised);

        HttpRequestMessage[] refused =
        [
            NotificationSigner.Request(Channel, "another-secret", body),
            NotificationSigner.Request(Channel, Secret, body, DateTimeOffset.UtcNow.AddMinutes(-6)),
            NotificationSigner.Request("no-such-channel", Secret, body),
            NotificationSigner.Request(Channel, Secret, "not json"),
            Unsigned(body)
        ];

        List<string> answers = [];
        using HttpClient client = fixture.Factory.CreateClient();
        foreach (HttpRequestMessage request in refused)
        {
            using HttpResponseMessage response = await client.SendAsync(request, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

            // The ids differ by request and the instance is the path it asked for; neither is a reason.
            answers.Add(PerRequest().Replace(await response.Content.ReadAsStringAsync(Ct), string.Empty));
        }

        answers.Distinct().Count().ShouldBe(1, "a refusal that reads differently says why it was refused");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.PaymentNotifications")).ShouldBe(0);
        (await fixture.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_reference_answers_409_and_writes_no_row()
    {
        (await PostAsync(NotificationSigner.Body("evt_1", "psp_never", ProviderNotification.Authorised)))
            .ShouldBe(HttpStatusCode.Conflict);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM payments.PaymentNotifications")).ShouldBe(0);
    }

    [Theory]
    [InlineData("PSP_N9")]
    [InlineData("psp_n9 ")]
    public async Task A_reference_spelled_another_way_is_not_the_one_held(string spelled)
    {
        await SeedPendingAsync("psp_n9");

        (await PostAsync(NotificationSigner.Body("evt_1", spelled, ProviderNotification.Authorised)))
            .ShouldBe(HttpStatusCode.Conflict);
        (await PostAsync(NotificationSigner.Body("evt_2", "psp_n9", ProviderNotification.Authorised)))
            .ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_body_over_the_cap_answers_413_whether_or_not_it_states_its_length()
    {
        byte[] large = Encoding.UTF8.GetBytes(new string(' ', NotificationEndpoints.MaxBodyBytes + 1));
        using HttpClient client = fixture.Factory.CreateClient();

        using HttpRequestMessage stated = new(HttpMethod.Post, $"/v1/payments/notifications/{Channel}")
        {
            Content = new ByteArrayContent(large)
        };
        (await client.SendAsync(stated, Ct)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        using HttpRequestMessage chunked = new(HttpMethod.Post, $"/v1/payments/notifications/{Channel}")
        {
            Content = new StreamContent(new MemoryStream(large))
        };
        chunked.Headers.TransferEncodingChunked = true;
        (await client.SendAsync(chunked, Ct)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task A_body_at_the_cap_is_read_and_judged_by_its_signature()
    {
        string body = new(' ', NotificationEndpoints.MaxBodyBytes);

        (await PostAsync(body)).ShouldBe(HttpStatusCode.Unauthorized, "signed and read, then malformed");
    }

    [Fact]
    public async Task A_channel_past_its_limit_answers_429_and_another_channel_is_served()
    {
        // A host of its own: the limit is the host's, and the fixture's must stay generous for every other test.
        await using WebApplicationFactory<Program> limited = fixture.DeriveHost(builder => builder
            .UseSetting($"{NotificationIngressOptions.SectionName}:PermitLimit", "2")
            .UseSetting(ProviderRegistration.BaseUrlKey("second"), PaymentsApiFactory.UnreachableProvider)
            .UseSetting(ProviderRegistration.ApiKeyKey("second"), PaymentsApiFactory.LocalProviderApiKey)
            .UseSetting(ProviderRegistration.NotificationSecretKey("second"), "second-secret"));
        using HttpClient client = limited.CreateClient();

        string body = NotificationSigner.Body("evt_1", "psp_never", ProviderNotification.Authorised);

        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.TooManyRequests);

        (await SendAsync(client, "second", "second-secret", body)).ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_refused_request_spends_no_channels_window_and_a_name_that_is_none_is_never_limited()
    {
        // ADR-245: the channel's window is taken after the signature, so refused traffic of any volume leaves it.
        await using WebApplicationFactory<Program> limited = fixture.DeriveHost(builder => builder
            .UseSetting($"{NotificationIngressOptions.SectionName}:PermitLimit", "1"));
        using HttpClient client = limited.CreateClient();

        string body = NotificationSigner.Body("evt_1", "psp_never", ProviderNotification.Authorised);

        for (int i = 0; i < 3; i++)
        {
            (await SendAsync(client, Channel, "another-secret", body)).ShouldBe(HttpStatusCode.Unauthorized);
            (await SendAsync(client, $"made-up-{i}", Secret, body)).ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.TooManyRequests);
        (await SendAsync(client, "made-up-3", Secret, body)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_address_past_its_window_answers_429_before_its_signature_is_read()
    {
        await using WebApplicationFactory<Program> limited = fixture.DeriveHost(builder => builder
            .UseSetting($"{NotificationIngressOptions.SectionName}:AddressPermitLimit", "2"));
        using HttpClient client = limited.CreateClient();

        string body = NotificationSigner.Body("evt_1", "psp_never", ProviderNotification.Authorised);

        (await SendAsync(client, Channel, "another-secret", body)).ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.Conflict);
        (await SendAsync(client, Channel, Secret, body)).ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task A_derived_host_starts_no_bus_to_outlive_it_on_the_fixtures_queues()
    {
        await using WebApplicationFactory<Program> derived = fixture.DeriveHost(_ => { });

        derived.Services.GetServices<IHostedService>().ShouldNotContain(
            service => service is MassTransitHostedService,
            "stopped before it is ready, MassTransit's bus starts anyway and takes the fixture's messages");
    }

    [Fact]
    public async Task No_log_line_holds_the_secret_the_signature_or_the_body()
    {
        await SeedPendingAsync("psp_n6");
        string body = NotificationSigner.Body("evt_secret_1", "psp_n6", ProviderNotification.Authorised);
        using HttpRequestMessage accepted = NotificationSigner.Request(Channel, Secret, body);
        string signature = accepted.Headers.GetValues(NotificationSigner.SignatureHeader).Single();

        using HttpClient client = fixture.Factory.CreateClient();
        (await client.SendAsync(accepted, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SendAsync(client, Channel, "another-secret", body)).ShouldBe(HttpStatusCode.Unauthorized);

        IReadOnlyCollection<string> lines = fixture.CapturedLogs.Everything;
        lines.ShouldContain(l => l.Contains("evt_secret_1", StringComparison.Ordinal), "the capture sees this request");
        lines.ShouldNotContain(l => l.Contains(Secret, StringComparison.Ordinal));
        lines.ShouldNotContain(l => l.Contains(signature, StringComparison.Ordinal));
        lines.ShouldNotContain(l => l.Contains("amountMinor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_counter_tags_a_channel_by_its_configured_name_or_as_unknown()
    {
        await SeedPendingAsync("psp_n7");
        fixture.Factory.Services.GetRequiredService<NotificationMetrics>();
        Meter mine = fixture.Factory.Services.GetRequiredService<IMeterFactory>().Create(NotificationMetrics.MeterName);

        List<(string Channel, string Outcome)> counted = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            // This host's meter, never one matched by name, since a MeterListener is process-wide.
            if (ReferenceEquals(instrument.Meter, mine) && instrument.Name == "payments.notifications")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            Dictionary<string, object?> read = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            lock (counted)
                counted.Add(((string)read["channel"]!, (string)read["outcome"]!));
        });
        listener.Start();

        string body = NotificationSigner.Body("evt_1", "psp_n7", ProviderNotification.Authorised);
        using HttpClient client = fixture.Factory.CreateClient();
        await SendAsync(client, Channel, Secret, body);
        await SendAsync(client, Channel, "another-secret", body);
        await SendAsync(client, "typed-by-a-caller", Secret, body);
        await SendAsync(
            client,
            Channel,
            Secret,
            NotificationSigner.Body("evt_2", "psp_never", ProviderNotification.Authorised));

        counted.ShouldBe(
            [
                (Channel, NotificationMetrics.Taken),
                (Channel, NotificationMetrics.Refused),
                (NotificationMetrics.UnknownChannel, NotificationMetrics.Refused),
                (Channel, NotificationMetrics.UnknownReference)
            ]);
    }

    private static HttpRequestMessage Unsigned(string body) =>
        new(HttpMethod.Post, $"/v1/payments/notifications/{Channel}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private async Task<HttpStatusCode> PostAsync(string body)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        return await SendAsync(client, Channel, Secret, body);
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string channel, string secret, string body)
    {
        using HttpRequestMessage request = NotificationSigner.Request(channel, secret, body);
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        return response.StatusCode;
    }

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.EndsWith(type, StringComparison.Ordinal));

    private Task<string?> ColumnAsync(Guid order, string column) =>
        fixture.ScalarAsync<string?>(
            $"SELECT Value = CAST({column} AS nvarchar(2048)) FROM payments.PaymentIntents WHERE OrderId = {{0}}",
            order);

    private Task<string> OutcomeAsync(string eventId) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Outcome FROM payments.PaymentNotifications WHERE EventId = {0}",
            eventId);

    /// <summary>An order and its intent as Start's answer left them, waiting on the customer.</summary>
    private async Task<Guid> SeedPendingAsync(string reference, string status = "Pending", bool cancelled = false)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt, CancelledAt)
            VALUES ({0}, {1}, 42.10, 'EUR', SYSDATETIMEOFFSET(), IIF({4} = 1, SYSDATETIMEOFFSET(), NULL));
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt)
            VALUES
                ({0}, {2}, 42.10, 'EUR', 'default', {3}, 'redirect', N'https://pay.invalid/1',
                 DATEADD(MINUTE, 15, SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            status,
            reference,
            cancelled);

        return order;
    }

    [System.Text.RegularExpressions.GeneratedRegex("\"(traceId|correlationId|instance)\":\"[^\"]*\"")]
    private static partial System.Text.RegularExpressions.Regex PerRequest();
}
