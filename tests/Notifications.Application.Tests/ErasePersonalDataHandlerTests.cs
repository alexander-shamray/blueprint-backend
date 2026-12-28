using Common.Application;
using Common.Domain;
using Notifications.Application.Privacy;
using Notifications.Application.Privacy.ErasePersonalData;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

public class ErasePersonalDataHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Request = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Subject = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static readonly ErasePersonalDataCommand Command = new(Request, Subject);

    private readonly FakeStore _store = new();
    private readonly FakeErasures _erasures = new();

    private ErasePersonalDataHandler Handler() => new(_store, _erasures, new FixedClock(Now));

    [Fact]
    public async Task Every_kind_of_row_is_erased_in_order_and_the_audit_row_counts_them_all()
    {
        _store.Waiting = 1;
        _store.Ended = 2;
        _store.WaitingDeliveries = 5;
        _store.EndedDeliveries = 6;
        _store.Orders = 3;
        _store.Contacts = 1;
        _store.Allowances = 1;
        _store.Devices = 2;
        _store.Consent = 4;

        Result<int> result = await Handler().HandleAsync(Command, TestContext.Current.CancellationToken);

        result.Value.ShouldBe(25);
        _store.Calls.ShouldBe(
            [
                "waiting",
                "ended",
                "waiting deliveries",
                "ended deliveries",
                "orders",
                "contact",
                "allowance",
                "devices",
                "consent"
            ],
            "the notices are found through the order records, so those go after them");
        PersonalDataErasure row = _erasures.Added.ShouldHaveSingleItem();
        row.Id.ShouldBe(Request);
        row.Count.ShouldBe(25, "the push design's section 6: the count includes the deliveries");
        _store.ConsentStampedAt.ShouldBe(Now, "ADR-120: the anonymising stamps when it ran");
        row.SubjectHash.ShouldBe(PersonalDataErasure.HashSubject(Request, Subject));
        _store.Requests.ShouldBe(
            Enumerable.Repeat(Request, 7),
            "every statement but the contact's and the allowance's keeps what was written under the request (ADR-138)");
    }

    [Fact]
    public async Task A_subject_with_nothing_here_is_still_recorded()
    {
        Result<int> result = await Handler().HandleAsync(Command, TestContext.Current.CancellationToken);

        result.Value.ShouldBe(0);
        _erasures.Added.ShouldHaveSingleItem().Count.ShouldBe(0);
        _erasures.Keyed.ShouldBe([(Request, Subject)], "a check for this subject no longer tries the row (ADR-390)");
    }

    [Fact]
    public async Task A_reissued_request_finds_its_row_and_reports_the_larger_count()
    {
        PersonalDataErasure first = PersonalDataErasure.Record(Request, Subject, 5, Now.AddDays(-1));
        first.ClearDomainEvents();
        _erasures.Existing[Request] = first;

        Result<int> result = await Handler().HandleAsync(Command, TestContext.Current.CancellationToken);

        result.Value.ShouldBe(5, "a reissue after a lost send reports what the first pass erased");
        _erasures.Added.ShouldBeEmpty("a second row for one request would break the key");
        first.Count.ShouldBe(5);
        first.ErasedAt.ShouldBe(Now);
        _erasures.Keyed.ShouldBe([(Request, Subject)], "a row from before keys gets one from its reissue (ADR-390)");
    }

    private sealed class FakeStore : INotificationsPersonalDataStore
    {
        public int Waiting { get; set; }

        public int Ended { get; set; }

        public int WaitingDeliveries { get; set; }

        public int EndedDeliveries { get; set; }

        public int Orders { get; set; }

        public int Contacts { get; set; }

        public int Allowances { get; set; }

        public int Devices { get; set; }

        public int Consent { get; set; }

        public DateTimeOffset? ConsentStampedAt { get; private set; }

        public List<string> Calls { get; } = [];

        /// <summary>The request each statement that keeps what was written under it was handed.</summary>
        public List<Guid> Requests { get; } = [];

        public Task<int> DeleteWaitingNoticesAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("waiting", Waiting, requestId);

        public Task<int> AnonymiseEndedNoticesAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("ended", Ended, requestId);

        public Task<int> DeleteWaitingDeliveriesAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("waiting deliveries", WaitingDeliveries, requestId);

        public Task<int> AnonymiseEndedDeliveriesAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("ended deliveries", EndedDeliveries, requestId);

        public Task<int> DeleteOrderRecordsAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("orders", Orders, requestId);

        public Task<int> DeleteContactAsync(Guid subjectId, CancellationToken ct) => Run("contact", Contacts);

        public Task<int> DeleteWaitingOrderNoticesAsync(Guid subjectId, Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> AnonymiseEndedOrderNoticesAsync(Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> DeleteWaitingOrderDeliveriesAsync(Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> AnonymiseEndedOrderDeliveriesAsync(Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> DeleteOrderRecordAsync(Guid subjectId, Guid orderId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> DeleteDeviceAllowanceAsync(Guid subjectId, CancellationToken ct) =>
            Run("allowance", Allowances);

        public Task<int> ClearDevicesAsync(Guid subjectId, Guid requestId, CancellationToken ct) =>
            Run("devices", Devices, requestId);

        public Task<int> AnonymiseConsentAsync(
            Guid subjectId,
            Guid requestId,
            DateTimeOffset now,
            CancellationToken ct)
        {
            ConsentStampedAt = now;
            return Run("consent", Consent, requestId);
        }

        private Task<int> Run(string call, int rows, Guid? requestId = null)
        {
            Calls.Add(call);
            if (requestId is { } request)
                Requests.Add(request);

            return Task.FromResult(rows);
        }
    }

    private sealed class FakeErasures : IPersonalDataErasureRepository
    {
        public Dictionary<Guid, PersonalDataErasure> Existing { get; } = [];

        public List<PersonalDataErasure> Added { get; } = [];

        public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
            Task.FromResult(Existing.GetValueOrDefault(requestId));

        public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) =>
            Task.FromResult(Existing.GetValueOrDefault(requestId)?.ClosedAt is not null);

        public Task<IReadOnlyList<Guid>> RequestsErasingAsync(
            Guid subjectId,
            DateTimeOffset sourcedAt,
            CancellationToken ct) =>
            throw new NotSupportedException();

        public List<(Guid Request, Guid Subject)> Keyed { get; } = [];

        public void Add(PersonalDataErasure erasure) => Added.Add(erasure);

        public Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct)
        {
            Keyed.Add((erasure.Id, subjectId));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
