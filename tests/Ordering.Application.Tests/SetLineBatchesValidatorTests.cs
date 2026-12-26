using Ordering.Application.Orders.Packing.SetLineBatches;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

public class SetLineBatchesValidatorTests
{
    private static readonly SetLineBatchesValidator Validator = new();

    private static readonly TakenBatch Batch = new("A", 1m);

    private static string[] Refused(IReadOnlyList<TakenBatch>? batches) =>
    [
        .. Validator
            .Validate(new SetLineBatchesCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), batches!))
            .Errors.Select(e => e.PropertyName)
    ];

    [Fact]
    public void As_many_batches_as_a_line_names_pass()
    {
        Refused([.. Enumerable.Repeat(Batch, SetLineBatchesValidator.MaxBatches)]).ShouldBeEmpty();
        Refused([]).ShouldBeEmpty();
    }

    [Fact]
    public void No_list_a_null_batch_and_a_batch_out_of_form_are_each_refused_on_their_field()
    {
        Refused(null).ShouldBe(["Batches"]);
        Refused([null!]).ShouldBe(["Batches"]);
        Refused([Batch, Batch with { Code = new string('A', LineBatch.MaxCodeLength + 1) }])
            .ShouldBe(["Batches[1].Code"]);
        Refused([Batch with { Quantity = null }]).ShouldBe(["Batches[0].Quantity"]);
    }

    [Fact]
    public void More_batches_than_a_line_names_are_one_failure_whatever_they_are() =>
        Refused([null!, .. Enumerable.Repeat(new TakenBatch("", null), SetLineBatchesValidator.MaxBatches)])
            .ShouldBe(["Batches"]);
}
