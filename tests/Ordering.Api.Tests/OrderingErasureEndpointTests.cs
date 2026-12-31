// Removed with: Privacy
using System.Diagnostics.Metrics;
using Common.Contracts;
using Common.Contracts.Privacy.V1;
using Common.Domain;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§11.7's erasure request over a real broker and database, since the harness replaces the endpoint.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderingErasureEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string PrivacyQueue = "privacy-completions";

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private static readonly Guid Subject = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Bystander = new("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private int _baseline;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.DeclarePrivacyCompletionsAsync();
        _baseline = await fixture.QueueDepthAsync(PrivacyQueue);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_subjects_orders_lose_their_id_and_address_and_a_bystanders_do_not()
    {
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);
        await SeedOrderAsync(Guid.CreateVersion7(), Bystander);
        string placedUnder = $"[\"{Guid.CreateVersion7()}\"]";
        await fixture.ExecuteAsync("UPDATE ordering.Orders SET ErasedUnder = {0}", placedUnder);

        await PublishRequestAsync(Guid.CreateVersion7());

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.Orders WHERE ErasedUnder = '[]'")).ShouldBe(
                1,
                "the anonymised order loses its requests with its id, and a bystander's keeps them");
        (await CountOrdersAsync(Subject)).ShouldBe(0);
        (await CountOrdersAsync(Guid.Empty)).ShouldBe(1, "the order stays, under the id that names nobody");
        (await CountOrdersAsync(Bystander)).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.Orders
            WHERE CustomerId = {0}
                AND ShipToLine1 = ''
                AND ShipToLine2 IS NULL
                AND ShipToCity = ''
                AND ShipToPostalCode = ''
                AND ShipToCountry = 'ZZ'
                AND ShipToApartment IS NULL
                AND ShipToEntrance IS NULL
                AND ShipToFloor IS NULL
                AND ShipToEntryCode IS NULL
                AND ShipToCourierComment IS NULL
                AND ShipToLeaveAtDoor = 0
                AND ShipToLatitude IS NULL
                AND ShipToLongitude IS NULL
            """,
            Guid.Empty)).ShouldBe(1, "every address field and delivery detail is cleared with the id (ADR-286)");
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.Orders
            WHERE CustomerId = {0}
                AND ShipToLine1 = '1 Rue Exemple'
                AND ShipToLine2 = 'Apt 2'
                AND ShipToCity = 'Paris'
                AND ShipToPostalCode = '75001'
                AND ShipToCountry = 'FR'
                AND ShipToApartment = '12'
                AND ShipToEntrance = 'B'
                AND ShipToFloor = '3'
                AND ShipToEntryCode = '1234#'
                AND ShipToCourierComment = 'Ring twice'
                AND ShipToLeaveAtDoor = 1
                AND ShipToLatitude = 48.860611
                AND ShipToLongitude = 2.337644
            """,
            Bystander)).ShouldBe(1, "a bystander keeps their whole address");
    }

    [Fact]
    public async Task The_subjects_summaries_lose_their_id_and_keep_their_counted_once_flags()
    {
        Guid order = Guid.CreateVersion7();
        await SeedSummaryAsync(order, Subject, counted: true);
        await SeedSummaryAsync(Guid.CreateVersion7(), Bystander, counted: true);

        await PublishRequestAsync(Guid.CreateVersion7());

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderSummaries WHERE CustomerId = {0}",
            Subject)).ShouldBe(0);
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.OrderSummaries
            WHERE OrderId = {0}
                AND CustomerId IS NULL
                AND PlacedCounted = 1
            """,
            order)).ShouldBe(1, "a delete would reset the flag a replayed event counts against");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderSummaries WHERE CustomerId = {0}",
            Bystander)).ShouldBe(1);
    }

    [Fact]
    public async Task The_subjects_cart_is_deleted_and_counted_and_another_customers_is_kept()
    {
        Guid request = Guid.CreateVersion7();
        foreach (Guid customer in new[] { Subject, Bystander })
        {
            await fixture.ExecuteAsync(
                """
                INSERT INTO ordering.Carts (CustomerId, Currency, Version, ChangedAt, Lines, Codes, DestinationCity)
                VALUES ({0}, 'EUR', 1, SYSDATETIMEOFFSET(), N'[]', N'[]', N'Almaty');
                """,
                customer);
        }

        await PublishRequestAsync(request);

        (await fixture.ScalarAsync<Guid>("SELECT Value = CustomerId FROM ordering.Carts")).ShouldBe(Bystander);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(1);
    }

    [Fact]
    public async Task What_the_subject_shared_or_returned_is_deleted_and_counted_and_a_bystanders_is_kept()
    {
        Guid request = Guid.CreateVersion7();
        Guid third = Guid.CreateVersion7();
        foreach (Guid sender in new[] { Subject, Bystander })
        {
            await fixture.ExecuteAsync(
                """
                INSERT INTO ordering.SharedCarts (SharedCartToken, Sender, Currency, Lines, ExpiresAt)
                VALUES (CRYPT_GEN_RANDOM(32), {0}, 'EUR', N'[]', SYSDATETIMEOFFSET());
                """,
                sender);
        }

        foreach ((Guid sender, Guid recipient) in new[] { (Subject, third), (third, Subject), (Bystander, third) })
        {
            await fixture.ExecuteAsync(
                """
                INSERT INTO ordering.ReturnedCarts
                    (Id, SharedCartToken, Sender, Recipient, CopyChangedAt, Currency, Differences, ReturnedAt)
                VALUES
                    (NEWID(), CRYPT_GEN_RANDOM(32), {0}, {1}, SYSDATETIMEOFFSET(), 'EUR', N'[]', SYSDATETIMEOFFSET());
                """,
                sender,
                recipient);
        }

        await PublishRequestAsync(request);

        (await fixture.ScalarAsync<Guid>("SELECT Value = Sender FROM ordering.SharedCarts")).ShouldBe(Bystander);
        (await fixture.ScalarAsync<Guid>("SELECT Value = Sender FROM ordering.ReturnedCarts")).ShouldBe(Bystander);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(3);
    }

    [Fact]
    public async Task The_audit_row_holds_a_count_and_a_hash_and_never_the_subject()
    {
        Guid request = Guid.CreateVersion7();
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);
        await SeedSummaryAsync(Guid.CreateVersion7(), Subject, counted: false);

        await PublishRequestAsync(request);

        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(2, "one order and one summary");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = SubjectHash FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(PersonalDataErasure.HashSubject(request, Subject));
    }

    [Fact]
    public async Task The_completion_is_sent_to_privacys_queue_once_the_erasure_has_committed()
    {
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);

        await PublishRequestAsync(Guid.CreateVersion7());

        await Eventually(
            CountCompletionsAsync,
            expected: 1,
            because: "the send is released when the consumer succeeds");
    }

    [Fact]
    public async Task A_subject_with_nothing_here_still_gets_an_audit_row_and_a_completion()
    {
        Guid request = Guid.CreateVersion7();

        await PublishRequestAsync(request);

        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(0);
        await Eventually(CountCompletionsAsync, expected: 1, because: "silence cannot be told from success (§11.7)");
    }

    [Fact]
    public async Task A_reissued_request_keeps_an_order_placed_under_it_and_its_summary()
    {
        Guid request = Guid.CreateVersion7();
        Guid before = Guid.CreateVersion7();
        Guid after = Guid.CreateVersion7();
        await SeedOrderAsync(before, Subject);
        await SeedSummaryAsync(before, Subject, counted: true);
        await PublishRequestAsync(request);

        await SeedOrderAsync(after, Subject);
        await SeedSummaryAsync(after, Subject, counted: true);
        await fixture.ExecuteAsync(
            "UPDATE ordering.Orders SET ErasedUnder = {0} WHERE Id = {1}",
            $"[\"{request}\"]",
            after);

        await PublishRequestAsync(request);

        const string Owner = "SELECT Value = CustomerId FROM ordering.Orders WHERE Id = {0}";
        (await fixture.ScalarAsync<Guid>(Owner, after))
            .ShouldBe(Subject, "it was placed after the request, so a reissue is not its erasure");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = ShipToLine1 FROM ordering.Orders WHERE Id = {0}",
            after)).ShouldBe("1 Rue Exemple");
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.OrderSummaries
            WHERE OrderId = {0}
                AND CustomerId = {1}
            """,
            after,
            Subject)).ShouldBe(1);
        (await fixture.ScalarAsync<Guid>(Owner, before)).ShouldBe(Guid.Empty);
    }

    [Fact]
    public async Task A_reissued_request_keeps_one_audit_row_and_reports_again()
    {
        Guid request = Guid.CreateVersion7();
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);
        await PublishRequestAsync(request);

        await PublishRequestAsync(request);

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
            "SELECT Value = Count FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(1, "the second pass found nothing and kept the first pass's count");
        await Eventually(CountCompletionsAsync, expected: 2, because: "a reissue makes the holder answer again");
    }

    [Fact]
    public async Task The_same_request_message_delivered_twice_is_erased_and_reported_once()
    {
        Guid request = Guid.CreateVersion7();
        PersonalDataDeleteRequested message = Requested(request);
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);

        // The filter counts a drop before it returns, so waiting on the instrument proves the drop happened (§9.5).
        using SemaphoreSlim suppressed = new(0);
        using MeterListener listener = new();

        listener.InstrumentPublished = (instrument, active) =>
        {
            if (instrument.Meter.Name == "Commerce.Messaging" &&
                instrument.Name == "messaging.inbox.suppressed")
            {
                active.EnableMeasurementEvents(instrument);
            }
        };

        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            if (TagValue(tags, "message") == nameof(PersonalDataDeleteRequested) &&
                TagValue(tags, "endpoint") == Ordering.Infrastructure.Messaging.DependencyInjection.PrivacyQueue)
            {
                suppressed.Release();
            }
        });

        listener.Start();

        await PublishRequestAsync(request, message);
        await PublishRequestAsync(request, message, drain: false);

        (await suppressed.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken))
            .ShouldBeTrue("the redelivery has to be counted as suppressed before the counts below are settled");

        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(1);
        await Eventually(CountCompletionsAsync, expected: 1, because: "the inbox dropped the second delivery");
    }

    [Fact]
    public async Task Privacys_close_stamps_the_audit_row_with_the_time_it_closed()
    {
        Guid request = Guid.CreateVersion7();
        await PublishRequestAsync(request);
        DateTimeOffset closedAt = DateTimeOffset.UtcNow.AddMinutes(-5);

        await PublishAsync(Closed(request, closedAt));

        (await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = ClosedAt FROM ordering.PersonalDataErasures WHERE RequestId = {0}",
            request)).ShouldBe(closedAt);
    }

    [Fact]
    public async Task A_late_copy_of_a_closed_request_erases_nothing_and_reports_nothing()
    {
        Guid request = Guid.CreateVersion7();
        await PublishRequestAsync(request);
        await PublishAsync(Closed(request, DateTimeOffset.UtcNow));
        await SeedOrderAsync(Guid.CreateVersion7(), Subject);

        await PublishRequestAsync(request);

        (await CountOrdersAsync(Subject)).ShouldBe(1, "what the customer placed after the close is not this request's");
        await Eventually(CountCompletionsAsync, expected: 1, because: "the first pass reported; the late copy did not");
    }

    private async Task SeedOrderAsync(Guid order, Guid customer) =>
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.Orders (
                Id,
                CustomerId,
                Status,
                PlacedAt,
                Currency,
                ShipToLine1,
                ShipToLine2,
                ShipToCity,
                ShipToPostalCode,
                ShipToCountry,
                ShipToApartment,
                ShipToEntrance,
                ShipToFloor,
                ShipToEntryCode,
                ShipToCourierComment,
                ShipToLeaveAtDoor,
                ShipToLatitude,
                ShipToLongitude
            )
            VALUES (
                {0},
                {1},
                'Placed',
                SYSDATETIMEOFFSET(),
                'EUR',
                '1 Rue Exemple',
                'Apt 2',
                'Paris',
                '75001',
                'FR',
                '12',
                'B',
                '3',
                '1234#',
                'Ring twice',
                1,
                48.860611,
                2.337644
            )
            """,
            order,
            customer);

    private async Task SeedSummaryAsync(Guid order, Guid customer, bool counted) =>
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.OrderSummaries (OrderId, Status, UpdatedAt, CustomerId, PlacedCounted)
            VALUES ({0}, 'Placed', SYSDATETIMEOFFSET(), {1}, {2})
            """,
            order,
            customer,
            counted ? 1 : 0);

    private static PersonalDataDeleteRequested Requested(Guid request) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = request,
        OccurredAt = DateTimeOffset.UtcNow,
        RequestId = request,
        SubjectId = Subject
    };

    private static PersonalDataDeleteClosed Closed(Guid request, DateTimeOffset closedAt) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = request,
        OccurredAt = closedAt,
        RequestId = request
    };

    private async Task PublishAsync(PersonalDataDeleteClosed message)
    {
        await fixture.Factory.Services.GetRequiredService<IBus>().Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            TestContext.Current.CancellationToken);

        await Eventually(
            async () => (await fixture.InboxAsync(message.MessageId)).Count,
            expected: 1,
            because: "the inbox row is written after the close has committed (§9.5)");
    }

    private async Task PublishRequestAsync(Guid request, PersonalDataDeleteRequested? sent = null, bool drain = true)
    {
        PersonalDataDeleteRequested message = sent ?? Requested(request);

        await fixture.Factory.Services.GetRequiredService<IBus>().Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            TestContext.Current.CancellationToken);

        if (drain)
        {
            await Eventually(
                async () => (await fixture.InboxAsync(message.MessageId)).Count,
                expected: 1,
                because: "the inbox row is written after the erasure has committed (§9.5)");
        }
    }

    private Task<int> CountOrdersAsync(Guid customer) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders WHERE CustomerId = {0}", customer);

    /// <summary>What reached Privacy's queue since this test began; nobody drains it and a reset keeps it.</summary>
    private async Task<int> CountCompletionsAsync() => await fixture.QueueDepthAsync(PrivacyQueue) - _baseline;

    private static async Task Eventually(Func<Task<int>> read, int expected, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        int actual = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            actual = await read();

            if (actual == expected)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        actual.ShouldBe(expected, because);
    }

    /// <summary>One tag off a measurement, read inside the callback since a span cannot be captured.</summary>
    private static string TagValue(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == name)
                return tag.Value?.ToString() ?? string.Empty;
        }

        return string.Empty;
    }
}
