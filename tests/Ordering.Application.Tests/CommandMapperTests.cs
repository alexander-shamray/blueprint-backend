using System.Reflection;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.FlagOrderForReview;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using AddedLine = Common.Contracts.Ordering.V2.AddedLine;
using AmendOrder = Common.Contracts.Ordering.V2.AmendOrder;
using LineQuantity = Common.Contracts.Ordering.V2.LineQuantity;
using MarkOrderPacked = Common.Contracts.Ordering.V2.MarkOrderPacked;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>§9.4's wire-to-command boundary: <c>ReviewReasons</c> and the mapper's own accepted list agree.</summary>
public class CommandMapperTests
{
    private static readonly Guid Order = Guid.Parse("8b3a5c21-4d7e-4f19-8c62-3e5a7b9d1c04");

    /// <summary>A command off the queue says so, or the handler would ask a consumer for a packer's claim (ADR-330).
    /// </summary>
    [Fact]
    public void A_packing_command_off_the_queue_is_the_system_s()
    {
        new AmendOrderMapper()
            .Map(new AmendOrder(Order, Guid.NewGuid(), []))
            .InitiatedBy.ShouldBe(CommandOrigin.System);
        new MarkOrderPackedMapper()
            .Map(new MarkOrderPacked(Order))
            .InitiatedBy.ShouldBe(CommandOrigin.System);
    }

    [Fact]
    public void An_amendments_added_products_cross_with_the_line_each_replaces()
    {
        AddedLine added = new(Guid.CreateVersion7(), 1.5m, Guid.CreateVersion7())
        {
            LocationId = Guid.CreateVersion7()
        };

        new AmendOrderMapper()
            .Map(new AmendOrder(Order, Guid.NewGuid(), []) { Added = [added] })
            .Added.ShouldNotBeNull()
            .ShouldHaveSingleItem()
            .ShouldBe(new AddedProduct(added.ProductId, 1.5m, added.ReplacesLineId, added.LocationId));
        new AmendOrderMapper().Map(new AmendOrder(Order, Guid.NewGuid(), [])).Added.ShouldBeNull();
        Should.Throw<ContractMappingException>(
            () => new AmendOrderMapper().Map(new AmendOrder(Order, Guid.NewGuid(), []) { Added = [null!] }));
    }

    [Fact]
    public void An_amended_line_crosses_with_the_location_it_moves_to_and_an_empty_one_never_does()
    {
        LineQuantity moved = new(Guid.CreateVersion7(), 1.5m) { LocationId = Guid.CreateVersion7() };
        LineQuantity kept = new(Guid.CreateVersion7(), 1m);

        new AmendOrderMapper()
            .Map(new AmendOrder(Order, Guid.NewGuid(), [moved, kept]))
            .Lines.ShouldBe(
                [new AmendedQuantity(moved.LineId, 1.5m, moved.LocationId), new AmendedQuantity(kept.LineId, 1m)]);
        Should.Throw<ContractMappingException>(() => new AmendOrderMapper().Map(
            new AmendOrder(Order, Guid.NewGuid(), [kept with { LocationId = Guid.Empty }])));
    }

    /// <summary>Read off the class, so this suite checks the mapper rather than keeping a third copy.</summary>
    private static string[] DeclaredCodes()
    {
        string[] codes =
        [
            .. typeof(ReviewReasons)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f is { IsLiteral: true, IsInitOnly: false })
                .Select(f => (string)f.GetRawConstantValue()!)
        ];

        // Anti-vacuity, not a census; the agreement test below pins the exact set.
        codes.Length.ShouldBeGreaterThanOrEqualTo(3);

        return codes;
    }

    public static TheoryData<string> ReviewReasonCodes()
    {
        TheoryData<string> data = [];
        foreach (string code in DeclaredCodes())
            data.Add(code);

        return data;
    }

    [Theory]
    [MemberData(nameof(ReviewReasonCodes))]
    public void Every_declared_review_reason_is_accepted(string code)
    {
        FlagOrderForReviewMapper mapper = new();

        FlagOrderForReviewCommand mapped = mapper.Map(new FlagOrderForReview(Order, code));

        mapped.OrderId.ShouldBe(Order);
        mapped.Reason.ShouldBe(code);
    }

    [Fact]
    public void The_mapper_accepts_exactly_the_codes_the_vocabulary_declares()
    {
        // The theory above stays green while the mapper accepts a code the class no longer declares.
        FlagOrderForReviewMapper.Known.ShouldBe(DeclaredCodes(), ignoreOrder: true);
    }

    [Fact]
    public void A_code_the_vocabulary_does_not_declare_is_refused()
    {
        // Reason is half ordering.OrderReviews' key, so an unknown code would open an escalation nobody resolves.
        FlagOrderForReviewMapper mapper = new();

        Should.Throw<ContractMappingException>(
            () => mapper.Map(new FlagOrderForReview(Order, "cancelled_after_payent")));
    }

    [Fact]
    public void The_mapper_is_what_makes_a_message_system_initiated()
    {
        CancelOrderCommand command = new CancelOrderMapper().Map(new CancelOrder(Order, CancelReasons.OutOfStock));

        // Both halves of what the mapper does: every recognised code could map to the wrong domain reason and this
        // test would still pass on the origin alone.
        command.InitiatedBy.ShouldBe(CommandOrigin.System);
        command.Reason.ShouldBe(CancellationReason.OutOfStock);
    }

    [Fact]
    public void An_unknown_reason_code_never_becomes_a_command()
    {
        // §9.4's retry policy ignores ContractMappingException, so this sends a malformed message to the error queue
        // on the first attempt rather than after a minute of backoff.
        CancelOrder message = new(Order, "invented_last_release");

        Should.Throw<ContractMappingException>(() => new CancelOrderMapper().Map(message));
    }

    [Fact]
    public void An_amendment_with_no_id_never_becomes_a_command()
    {
        // The order would record the empty id, and every later sender that left it out would be a silent duplicate.
        AmendOrder message = new(Order, Guid.Empty, [new LineQuantity(Guid.NewGuid(), 1m)]);

        Should.Throw<ContractMappingException>(() => new AmendOrderMapper().Map(message));
    }

    [Fact]
    public void An_amendment_with_a_null_line_never_becomes_a_command()
    {
        AmendOrder message = new(Order, Guid.NewGuid(), [null!]);

        Should.Throw<ContractMappingException>(() => new AmendOrderMapper().Map(message));
    }

    [Fact]
    public void An_amendment_with_more_lines_than_an_order_holds_never_becomes_a_command()
    {
        // The validator's refusal would be a fault, which the endpoint retries.
        LineQuantity[] lines =
            [.. Enumerable.Range(0, OrderLimits.MaxLines + 1).Select(_ => new LineQuantity(Guid.NewGuid(), 1m))];
        AddedLine[] added =
            [.. Enumerable.Range(0, OrderLimits.MaxLines + 1).Select(_ => new AddedLine(Guid.NewGuid(), 1m, null))];
        AmendOrder message = new(Order, Guid.NewGuid(), lines[..OrderLimits.MaxLines])
        {
            Added = added[..OrderLimits.MaxLines]
        };

        Should.NotThrow(() => new AmendOrderMapper().Map(message));
        Should.Throw<ContractMappingException>(() => new AmendOrderMapper().Map(message with { Lines = lines }));
        Should.Throw<ContractMappingException>(() => new AmendOrderMapper().Map(message with { Added = added }));
    }
}
