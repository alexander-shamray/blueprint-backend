using Common.Domain;
using Privacy.Domain.ErasureRequests;
using Privacy.Domain.ErasureRequests.Events;
using Shouldly;
using Xunit;

namespace Privacy.Domain.Tests;

/// <summary>A request about a worker, whose holders may keep a record past it (ADR-276).</summary>
public class WorkerErasureRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Request = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Subject = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Operator = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly TimeSpan Slo = TimeSpan.FromDays(30);
    private static readonly TimeSpan Limit = TimeSpan.FromDays(2_000);

    [Fact]
    public void Each_kind_is_asked_about_by_an_event_of_its_own()
    {
        Raise(SubjectKind.Worker, Limit).DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new WorkerErasureRequestedDomainEvent(Request, Subject, Now));
        Raise(SubjectKind.Customer, TimeSpan.Zero).DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new ErasureRequestedDomainEvent(Request, Subject, Now));
    }

    [Fact]
    public void A_reissue_asks_the_holders_of_the_same_kind()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit);
        request.ClearDomainEvents();

        request.Reissue(Slo, Now.AddDays(31)).ShouldBeTrue();

        request.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new WorkerErasureRequestedDomainEvent(Request, Subject, Now.AddDays(31)));
    }

    [Fact]
    public void A_kind_nobody_is_asked_about_is_refused()
    {
        Should.Throw<DomainException>(() => Raise((SubjectKind)7, TimeSpan.Zero));
    }

    [Fact]
    public void The_latest_a_record_may_be_kept_counts_from_the_raise_and_a_reissue_only_makes_it_later()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit);
        request.MayRetainUntil.ShouldBe(Now + Limit);

        request.Reissue(Slo, Now.AddDays(31), Limit - TimeSpan.FromDays(1));
        request.MayRetainUntil.ShouldBe(Now + Limit, "a shorter limit moves nothing");
        request.Reissue(Slo, Now.AddDays(31));
        request.MayRetainUntil.ShouldBe(Now + Limit, "nor does none");

        request.Reissue(Slo, Now.AddDays(31), Limit + TimeSpan.FromDays(1));
        request.MayRetainUntil.ShouldBe(Now + Limit + TimeSpan.FromDays(1), "from the raise, not the reissue");
    }

    [Fact]
    public void A_reissue_under_a_limit_gives_one_to_a_request_raised_with_none()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, TimeSpan.Zero, "payroll");
        request.MayRetainUntil.ShouldBeNull();
        request.RecordCompletion("payroll", 4, Now, Now + Limit).ShouldBe(CompletionOutcome.RetainedTooLong);

        request.Reissue(Slo, Now.AddDays(31), Limit).ShouldBeTrue();

        request.MayRetainUntil.ShouldBe(Now + Limit);
        request.RecordCompletion("payroll", 4, Now.AddDays(31), Now + Limit).ShouldBe(CompletionOutcome.Counted);
        request.Status.ShouldBe(ErasureStatus.Closed);
    }

    [Fact]
    public void A_limit_that_is_negative_or_past_the_longest_is_refused_and_the_longest_is_taken()
    {
        Should.Throw<DomainException>(() => Raise(SubjectKind.Worker, TimeSpan.FromTicks(-1)));
        Should.Throw<DomainException>(
            () => Raise(SubjectKind.Worker, ErasureRequest.MaxRetentionLimit + TimeSpan.FromTicks(1)));

        Raise(SubjectKind.Worker, ErasureRequest.MaxRetentionLimit)
            .MayRetainUntil.ShouldBe(Now + ErasureRequest.MaxRetentionLimit);
    }

    [Fact]
    public void A_request_about_a_customer_takes_no_limit()
    {
        Should.Throw<DomainException>(() => Raise(SubjectKind.Customer, TimeSpan.FromDays(1)));
        Should.Throw<DomainException>(
            () => Raise(SubjectKind.Customer, TimeSpan.Zero).Reissue(Slo, Now, TimeSpan.FromDays(1)));
    }

    [Fact]
    public void A_record_kept_to_the_last_admitted_moment_closes_the_request_and_outlasts_it()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit, "payroll");

        request.RecordCompletion("payroll", 4, Now.AddHours(1), Now + Limit).ShouldBe(CompletionOutcome.Counted);

        request.Status.ShouldBe(ErasureStatus.Closed);
        request.SubjectId.ShouldBeNull("Privacy lets the id go although the holder keeps a record");
        request.Completions.ShouldHaveSingleItem().RetainedUntil.ShouldBe(Now + Limit);
        request.DomainEvents.OfType<ErasureRequestClosedDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public void A_record_kept_past_the_limit_is_recorded_and_leaves_its_holder_missing()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit, "payroll");
        DateTimeOffset tooLong = Now + Limit + TimeSpan.FromTicks(1);

        request.RecordCompletion("payroll", 4, Now, tooLong).ShouldBe(CompletionOutcome.RetainedTooLong);

        request.Status.ShouldBe(ErasureStatus.Open);
        request.Missing.ShouldBe(["payroll"]);
        ErasureCompletion heard = request.Completions.ShouldHaveSingleItem();
        heard.Counted.ShouldBeFalse();
        heard.RetainedUntil.ShouldBe(tooLong);
    }

    [Theory]
    [InlineData(SubjectKind.Customer)]
    [InlineData(SubjectKind.Worker)]
    public void With_no_limit_an_answer_that_keeps_anything_is_not_counted(SubjectKind kind)
    {
        ErasureRequest request = Raise(kind, TimeSpan.Zero, "ordering");

        request.RecordCompletion("ordering", 1, Now, Now).ShouldBe(CompletionOutcome.RetainedTooLong);

        request.Status.ShouldBe(ErasureStatus.Open);
    }

    [Fact]
    public void A_holder_that_answers_again_within_the_limit_is_counted_then_and_closes_the_request()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit, "payroll");
        request.RecordCompletion("payroll", 4, Now, DateTimeOffset.MaxValue);

        request.RecordCompletion("payroll", 0, Now.AddDays(1), Now + Limit).ShouldBe(CompletionOutcome.Counted);

        request.Status.ShouldBe(ErasureStatus.Closed);
        ErasureCompletion heard = request.Completions.ShouldHaveSingleItem();
        heard.Count.ShouldBe(4);
        heard.RetainedUntil.ShouldBe(Now + Limit, "the newest answer says what the holder keeps");
    }

    [Fact]
    public void A_counted_holder_that_now_keeps_a_record_too_long_is_missing_again()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit, "payroll", "couriers");
        request.RecordCompletion("payroll", 4, Now).ShouldBe(CompletionOutcome.Counted);

        request.RecordCompletion("payroll", 0, Now.AddDays(1), DateTimeOffset.MaxValue)
            .ShouldBe(CompletionOutcome.RetainedTooLong);

        request.Missing.ShouldBe(["payroll", "couriers"]);
    }

    [Fact]
    public void Adding_a_holder_that_keeps_a_record_too_long_does_not_count_its_answer()
    {
        ErasureRequest request = Raise(SubjectKind.Worker, Limit, "couriers");
        request.RecordCompletion("payroll", 4, Now, DateTimeOffset.MaxValue).ShouldBe(CompletionOutcome.Unexpected);

        request.AmendResponders(["payroll"], [], "payroll was left out", Operator, Now).ShouldBeFalse();

        request.Completions.ShouldHaveSingleItem().Counted.ShouldBeFalse();
        request.Missing.ShouldBe(["couriers", "payroll"]);
    }

    private static ErasureRequest Raise(SubjectKind kind, TimeSpan limit, params string[] responders) =>
        ErasureRequest.Raise(
            Request,
            Subject,
            responders.Length == 0 ? ["payroll"] : responders,
            Slo,
            Now,
            kind,
            limit);
}
