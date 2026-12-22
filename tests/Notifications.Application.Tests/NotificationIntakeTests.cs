using Common.Contracts.Ordering.V1;
using Microsoft.Extensions.Logging;
using Notifications.Application.Delivery;
using Notifications.Application.Intake;
using Notifications.Application.Preferences;
using Notifications.Application.Preferences.SetPreference;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

/// <summary>
/// §3.2's Consumes column at the command: each event writes one pending row and calls nothing, and Ordering's three
/// write the order record in whichever order they arrive, to one final state (ADR-049).
/// </summary>
public class NotificationIntakeTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cancelled = Now.AddMinutes(7);

    private readonly FakeNotifications _notifications = new();
    private readonly FakeOrderRecords _orders = new();
    private readonly FakeJournal _journal = new();
    private readonly CapturingLogger<RecordNotificationHandler> _log = new();

    private RecordNotificationHandler Handler(bool push = false, bool sms = false) =>
        new(
            _notifications,
            _orders,
            new DeliveryChannels(push, sms),
            _journal,
            new RequiredPairs([]),
            new FixedClock(Now),
            _log);

    private static NotificationParameters For(Guid order) => new() { OrderId = order, OccurredAt = Now };

    private static RecordNotificationCommand Placed(Guid order, Guid customer) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TemplateKeys.OrderPlaced,
            For(order) with { Amount = 42.10m, Currency = "KZT" },
            new OrderFact(customer, Cancellation: null));

    private static RecordNotificationCommand Confirmed(Guid order, Guid customer) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TemplateKeys.OrderConfirmed,
            For(order) with { Amount = 42.10m, Currency = "KZT" },
            new OrderFact(customer, Cancellation: null));

    private static RecordNotificationCommand CancelledBy(Guid order, Guid customer, string reason, string? origin) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TemplateKeys.OrderCancelled,
            For(order) with { CancelReason = reason },
            new OrderFact(customer, new OrderCancellation(reason, origin, Cancelled)));

    private static RecordNotificationCommand Reminder(Guid reminder, Guid customer) =>
        new(
            Guid.CreateVersion7(),
            reminder,
            TemplateKeys.RunningOut,
            For(reminder),
            new OrderFact(customer, Cancellation: null));

    private static RecordNotificationCommand Declined(Guid order) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), TemplateKeys.PaymentDeclined, For(order), Order: null);

    /// <summary>Every order the three of Ordering's events can arrive in, since §9.4 orders none of them.</summary>
    public static TheoryData<string[]> EveryArrivalOrder => new()
    {
        { ["placed", "confirmed", "cancelled"] },
        { ["placed", "cancelled", "confirmed"] },
        { ["confirmed", "placed", "cancelled"] },
        { ["confirmed", "cancelled", "placed"] },
        { ["cancelled", "placed", "confirmed"] },
        { ["cancelled", "confirmed", "placed"] }
    };

    [Fact]
    public async Task An_event_owes_one_pending_notice_naming_its_order_and_nobody_yet()
    {
        Guid order = Guid.CreateVersion7();
        RecordNotificationCommand command = Placed(order, Guid.CreateVersion7());

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        Notification row = _notifications.Added.ShouldHaveSingleItem();
        row.EventId.ShouldBe(command.EventId);
        row.TemplateKey.ShouldBe(TemplateKeys.OrderPlaced);
        row.OrderId.ShouldBe(order);
        row.Status.ShouldBe(NotificationStatus.Pending);
        row.CustomerId.ShouldBeNull("the worker copies the customer from the order record");
        row.CreatedAt.ShouldBe(Now);
        ParametersFormat.Read(row.Parameters).ShouldBe(command.Parameters);
    }

    [Fact]
    public async Task The_order_record_keeps_the_requests_its_first_event_names()
    {
        Guid order = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();
        RecordNotificationCommand command = Placed(order, Guid.CreateVersion7()) with
        {
            Order = new OrderFact(Guid.CreateVersion7(), Cancellation: null, ErasedUnder: [request])
        };

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem().ErasedUnder.ShouldBe([request]);
    }

    [Fact]
    public async Task The_order_record_keeps_the_earliest_occurred_at_of_the_events_that_wrote_it()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        RecordNotificationCommand first = Placed(order, customer) with
        {
            Parameters = For(order) with { OccurredAt = Now.AddMinutes(-10) }
        };
        RecordNotificationCommand later = Confirmed(order, customer) with
        {
            Parameters = For(order) with { OccurredAt = Now.AddMinutes(-5) }
        };

        await Handler().HandleAsync(first, TestContext.Current.CancellationToken);
        await Handler().HandleAsync(later, TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem()
            .SourcedAt.ShouldBe(Now.AddMinutes(-10), "the later event does not move it forward");
    }

    [Fact]
    public async Task A_forward_dated_event_stamps_the_record_no_later_than_it_was_recorded()
    {
        Guid order = Guid.CreateVersion7();
        RecordNotificationCommand command = Placed(order, Guid.CreateVersion7()) with
        {
            Parameters = For(order) with { OccurredAt = Now.AddDays(3) }
        };

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem().SourcedAt.ShouldBe(Now, "an event cannot occur after it is recorded");
    }

    [Fact]
    public async Task An_earlier_event_arriving_second_moves_the_records_sourced_at_back()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        RecordNotificationCommand first = Confirmed(order, customer) with
        {
            Parameters = For(order) with { OccurredAt = Now.AddMinutes(-5) }
        };
        RecordNotificationCommand earlier = Placed(order, customer) with
        {
            Parameters = For(order) with { OccurredAt = Now.AddMinutes(-10) }
        };

        await Handler().HandleAsync(first, TestContext.Current.CancellationToken);
        await Handler().HandleAsync(earlier, TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem().SourcedAt.ShouldBe(Now.AddMinutes(-10));
    }

    [Fact]
    public async Task A_redelivery_past_the_inbox_records_no_second_notice()
    {
        RecordNotificationCommand command = Placed(Guid.CreateVersion7(), Guid.CreateVersion7());

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);
        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        _notifications.Added.Count.ShouldBe(1, "the unique key is the line behind §9.5's inbox, and it is not reached");
        _orders.Added.Count.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(EveryArrivalOrder))]
    public async Task Ordering_s_three_events_leave_one_record_in_every_arrival_order(string[] arrivals)
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();

        foreach (string arrival in arrivals)
        {
            RecordNotificationCommand command = arrival switch
            {
                "placed" => Placed(order, customer),
                "confirmed" => Confirmed(order, customer),
                _ => CancelledBy(order, customer, CancelReasons.PaymentDeclined, CancelOrigins.Workflow)
            };

            await Handler().HandleAsync(command, TestContext.Current.CancellationToken);
        }

        OrderRecord record = _orders.Added.ShouldHaveSingleItem("whichever arrives first creates it, alone");
        record.CustomerId.ShouldBe(customer);
        record.CancelledAt.ShouldBe(Cancelled, "a cancellation is never cleared by a later Placed or Confirmed");
        record.CancelReason.ShouldBe(CancelReasons.PaymentDeclined);
        record.CancelOrigin.ShouldBe(CancelOrigins.Workflow);
        _notifications.Added.Select(n => n.TemplateKey).ShouldBe(
            [TemplateKeys.OrderPlaced, TemplateKeys.OrderConfirmed, TemplateKeys.OrderCancelled],
            ignoreOrder: true);
    }

    [Fact]
    public async Task A_cancellation_first_is_a_tombstone_the_late_placement_leaves_alone()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();

        await Handler().HandleAsync(
            CancelledBy(order, customer, CancelReasons.CustomerRequest, CancelOrigins.User),
            TestContext.Current.CancellationToken);

        OrderRecord tombstone = _orders.Added.ShouldHaveSingleItem();
        tombstone.CancelOrigin.ShouldBe(CancelOrigins.User);

        await Handler().HandleAsync(Placed(order, customer), TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem().ShouldBeSameAs(tombstone);
        tombstone.CancelledAt.ShouldBe(Cancelled);
        tombstone.CancelOrigin.ShouldBe(CancelOrigins.User);
    }

    [Fact]
    public async Task A_second_cancellation_keeps_the_first_and_says_so()
    {
        Guid order = Guid.CreateVersion7();
        Guid customer = Guid.CreateVersion7();
        await Handler().HandleAsync(
            CancelledBy(order, customer, CancelReasons.PaymentDeclined, CancelOrigins.Workflow),
            TestContext.Current.CancellationToken);

        await Handler().HandleAsync(
            CancelledBy(order, customer, CancelReasons.CustomerRequest, CancelOrigins.User),
            TestContext.Current.CancellationToken);

        _orders.Added.ShouldHaveSingleItem().CancelOrigin.ShouldBe(CancelOrigins.Workflow);
        _log.Entries.ShouldContain(e => e.EventId.Name == "CancellationKept");
    }

    [Fact]
    public async Task An_event_naming_no_customer_writes_no_order_record()
    {
        await Handler().HandleAsync(Declined(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        _notifications.Added.ShouldHaveSingleItem().TemplateKey.ShouldBe(TemplateKeys.PaymentDeclined);
        _orders.Added.ShouldBeEmpty("four events name an order alone, and the row waits for Ordering's to name one");
    }

    [Fact]
    public async Task The_notice_keeps_the_correlation_id_its_event_carried()
    {
        RecordNotificationCommand command = Declined(Guid.CreateVersion7());

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        _notifications.Added.ShouldHaveSingleItem().CorrelationId.ShouldBe(command.CorrelationId);
    }

    [Fact]
    public async Task A_tracking_number_that_fails_the_check_is_dropped_and_the_notice_still_recorded()
    {
        // A right-to-left override, which would display a stranger's text in an order nobody wrote.
        string spoofed = $"1Z999{(char)0x202E}AA1";
        RecordNotificationCommand command = new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TemplateKeys.ShipmentDispatched,
            For(Guid.CreateVersion7()) with { TrackingNumber = spoofed },
            Order: null);

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        Notification row = _notifications.Added.ShouldHaveSingleItem();
        ParametersFormat.Read(row.Parameters).TrackingNumber.ShouldBeNull();
        row.Parameters.ShouldNotContain("1Z999");

        (LogLevel level, EventId id, string message) = _log.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        id.Name.ShouldBe("Dropped");
        message.ShouldContain(nameof(NotificationParameters.TrackingNumber));
        message.ShouldNotContain("1Z999", Case.Sensitive, "the log names the member, never another service's value");
    }

    [Fact]
    public async Task A_currency_and_a_cancellation_s_codes_that_fail_the_check_are_dropped()
    {
        Guid order = Guid.CreateVersion7();
        RecordNotificationCommand command = new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TemplateKeys.OrderCancelled,
            For(order) with { Currency = "kzt", CancelReason = "Out Of Stock" },
            new OrderFact(Guid.CreateVersion7(), new OrderCancellation("Out Of Stock", "SYSTEM", Cancelled)));

        await Handler().HandleAsync(command, TestContext.Current.CancellationToken);

        NotificationParameters stored = ParametersFormat.Read(_notifications.Added.ShouldHaveSingleItem().Parameters);
        stored.Currency.ShouldBeNull();
        stored.CancelReason.ShouldBeNull("the renderer phrases an absent code with its map's generic phrase");

        OrderRecord record = _orders.Added.ShouldHaveSingleItem();
        record.CancelledAt.ShouldBe(Cancelled, "the cancellation is the fact; a malformed reason does not unmake it");
        record.CancelReason.ShouldBeNull();
        record.CancelOrigin.ShouldBeNull();
    }

    [Fact]
    public async Task With_no_push_app_named_an_event_owes_its_mail_notice_alone()
    {
        await Handler().HandleAsync(Placed(Guid.CreateVersion7(), Guid.CreateVersion7()), Ct);

        _notifications.Added.ShouldHaveSingleItem().Channel.ShouldBe(ConsentVocabulary.Email);
    }

    [Fact]
    public async Task With_a_push_app_named_an_event_owes_a_notice_on_each_channel_with_one_set_of_values()
    {
        RecordNotificationCommand placed = Placed(Guid.CreateVersion7(), Guid.CreateVersion7());

        await Handler(push: true).HandleAsync(placed, Ct);

        _notifications.Added.Select(n => n.Channel).ShouldBe([ConsentVocabulary.Email, ConsentVocabulary.Push]);
        _notifications.Added.ShouldAllBe(n => n.EventId == placed.EventId && n.Status == NotificationStatus.Pending);
        _notifications.Added[1].Parameters.ShouldBe(_notifications.Added[0].Parameters);
        _notifications.Added[1].CorrelationId.ShouldBe(_notifications.Added[0].CorrelationId);
    }

    [Fact]
    public async Task A_redelivery_after_the_first_push_app_is_named_writes_the_push_notice_alone()
    {
        RecordNotificationCommand placed = Placed(Guid.CreateVersion7(), Guid.CreateVersion7());
        await Handler().HandleAsync(placed, Ct);

        await Handler(push: true).HandleAsync(placed, Ct);
        await Handler(push: true).HandleAsync(placed, Ct);

        _notifications.Added.Select(n => n.Channel).ShouldBe([ConsentVocabulary.Email, ConsentVocabulary.Push]);
    }

    [Fact]
    public async Task With_an_sms_provider_named_an_event_owes_an_sms_notice_with_or_without_a_push_app()
    {
        await Handler(sms: true).HandleAsync(Placed(Guid.CreateVersion7(), Guid.CreateVersion7()), Ct);
        _notifications.Added.Select(n => n.Channel).ShouldBe([ConsentVocabulary.Email, ConsentVocabulary.Sms]);

        _notifications.Added.Clear();
        await Handler(push: true, sms: true).HandleAsync(Placed(Guid.CreateVersion7(), Guid.CreateVersion7()), Ct);
        _notifications.Added.Select(n => n.Channel).ShouldBe(ConsentVocabulary.Channels);
    }

    [Fact]
    public async Task A_reminder_nobody_opted_in_to_leaves_nothing_at_all()
    {
        await Handler(push: true, sms: true).HandleAsync(Reminder(Guid.CreateVersion7(), Guid.CreateVersion7()), Ct);

        _notifications.Added.ShouldBeEmpty();
        _orders.Added.ShouldBeEmpty("a record would name a customer this service has nothing to tell");
    }

    [Fact]
    public async Task A_reminder_is_owed_on_the_channels_its_customer_has_on_and_its_record_names_them()
    {
        (Guid reminder, Guid customer) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        _journal.Set(customer, TemplateKeys.RunningOut, ConsentVocabulary.Push, optedIn: true);
        _journal.Set(customer, TemplateKeys.RunningOut, ConsentVocabulary.Email, optedIn: false);

        await Handler(push: true, sms: true).HandleAsync(Reminder(reminder, customer), Ct);

        Notification owed = _notifications.Added.ShouldHaveSingleItem();
        owed.Channel.ShouldBe(ConsentVocabulary.Push);
        owed.OrderId.ShouldBe(reminder);
        _orders.Added.ShouldHaveSingleItem().CustomerId.ShouldBe(customer);
    }

    [Fact]
    public async Task A_reminder_opted_in_to_on_a_channel_the_deployment_does_not_serve_leaves_nothing()
    {
        Guid customer = Guid.CreateVersion7();
        _journal.Set(customer, TemplateKeys.RunningOut, ConsentVocabulary.Sms, optedIn: true);

        await Handler().HandleAsync(Reminder(Guid.CreateVersion7(), customer), Ct);

        _notifications.Added.ShouldBeEmpty();
        _orders.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_s_notice_is_recorded_whatever_the_journal_holds_and_the_send_decides()
    {
        Guid customer = Guid.CreateVersion7();
        _journal.Set(customer, TemplateKeys.OrderPlaced, ConsentVocabulary.Email, optedIn: false);

        await Handler().HandleAsync(Placed(Guid.CreateVersion7(), customer), Ct);

        _notifications.Added.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_opt_in_notice_whose_event_names_no_customer_faults()
    {
        RecordNotificationCommand nameless =
            Reminder(Guid.CreateVersion7(), Guid.CreateVersion7()) with { Order = null };

        await Should.ThrowAsync<InvalidOperationException>(() => Handler().HandleAsync(nameless, Ct));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeNotifications : INotificationRepository
    {
        public List<Notification> Added { get; } = [];

        public Task<bool> ExistsAsync(Guid eventId, string templateKey, string channel, CancellationToken ct) =>
            Task.FromResult(
                Added.Exists(n => n.EventId == eventId && n.TemplateKey == templateKey && n.Channel == channel));

        public Task<Notification?> GetAsync(Guid notificationId, CancellationToken ct) =>
            Task.FromResult(Added.Find(n => n.NotificationId == notificationId));

        public void Add(Notification notification) => Added.Add(notification);
    }

    private sealed class FakeOrderRecords : IOrderRecordRepository
    {
        public List<OrderRecord> Added { get; } = [];

        public Task<OrderRecord?> GetAsync(Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException("The intake reads the record held, so an erasure's held read waits on it.");

        public Task<OrderRecord?> GetHeldAsync(Guid orderId, Guid customerId, CancellationToken ct) =>
            Task.FromResult(Added.Find(r => r.OrderId == orderId));

        public void Add(OrderRecord record) => Added.Add(record);
    }

    private sealed class FakeJournal : IConsentJournal
    {
        private readonly Dictionary<(Guid Subject, ConsentPair Pair), ConsentEntry> _newest = [];

        public void Set(Guid subject, string topic, string channel, bool optedIn) =>
            _newest[(subject, new ConsentPair(topic, channel))] =
                new ConsentEntry(Guid.CreateVersion7(), topic, channel, optedIn, Now, "commerce-app", null);

        public Task<IReadOnlyList<ConsentEntry>> NewestAsync(Guid subjectId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ConsentEntry?> NewestAsync(Guid subjectId, ConsentPair pair, CancellationToken ct) =>
            Task.FromResult(_newest.GetValueOrDefault((subjectId, pair)));

        public Task<ConsentAppend> AppendAsync(
            SetPreferenceCommand command,
            IReadOnlyList<Guid> erasedUnder,
            DateTimeOffset now,
            CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // The formatted message rather than the raw state, so an assertion can read what a log store would hold.
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
