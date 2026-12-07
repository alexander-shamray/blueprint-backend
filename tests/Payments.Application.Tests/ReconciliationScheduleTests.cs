using Payments.Application.Reconciliation;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-252: a payment is asked about less often the longer its provider has nothing to say.</summary>
public class ReconciliationScheduleTests
{
    private static readonly ReconciliationPacing Pacing = new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(3, 8)]
    [InlineData(4, 15)]
    [InlineData(400, 15)]
    [InlineData(-1, 1)]
    public void The_wait_doubles_up_to_the_ceiling(int attempts, int minutes)
    {
        ReconciliationSchedule.Delay(attempts, ReconciliationOutcomes.Pending, Pacing)
            .ShouldBe(TimeSpan.FromMinutes(minutes));
    }

    [Theory]
    [InlineData(ReconciliationOutcomes.Mismatch)]
    [InlineData(ReconciliationOutcomes.Conflict)]
    [InlineData(ReconciliationOutcomes.Unapplied)]
    [InlineData(ReconciliationOutcomes.Unreturned)]
    public void An_outcome_for_a_person_waits_the_ceiling_at_once(string outcome)
    {
        ReconciliationSchedule.Delay(0, outcome, Pacing).ShouldBe(TimeSpan.FromMinutes(15));
    }
}
