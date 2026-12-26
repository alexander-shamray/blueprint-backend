using FluentValidation.TestHelper;
using Inventory.Application.Stock.ImportStock;
using Inventory.Domain.Stock;
using Shouldly;
using Xunit;

namespace Inventory.Application.Tests;

/// <summary>ADR-332's two refusals: of a call whose shape is wrong, and of one record alone.</summary>
public class ImportStockValidatorTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly ImportStockValidator _validator = new();

    private static ImportStockCommand Final() =>
        new(
            Guid.CreateVersion7(),
            nameof(ImportKind.Changes),
            Guid.CreateVersion7(),
            Last: true,
            [new StockRecord(Guid.CreateVersion7(), "A", 1)],
            [Guid.CreateVersion7()],
            At);

    private static ImportStockCommand Earlier() => Final() with { Last = false, SettledOrderIds = null, AsOf = null };

    [Fact]
    public void A_final_page_and_an_earlier_one_pass()
    {
        _validator.TestValidate(Final()).ShouldNotHaveAnyValidationErrors();
        _validator
            .TestValidate(Final() with { SettledOrderIds = null, Records = [] })
            .ShouldNotHaveAnyValidationErrors();
        _validator.TestValidate(Earlier()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Only_a_final_page_settles_and_confirms_and_it_must_confirm()
    {
        _validator
            .TestValidate(Earlier() with { SettledOrderIds = [Guid.CreateVersion7()] })
            .ShouldHaveValidationErrorFor(c => c.SettledOrderIds);
        _validator.TestValidate(Earlier() with { AsOf = At }).ShouldHaveValidationErrorFor(c => c.AsOf);
        _validator.TestValidate(Final() with { AsOf = null }).ShouldHaveValidationErrorFor(c => c.AsOf);
    }

    [Fact]
    public void An_omitted_or_unknown_member_is_refused()
    {
        _validator
            .TestValidate(Final() with { LocationId = Guid.Empty })
            .ShouldHaveValidationErrorFor(c => c.LocationId);
        _validator.TestValidate(Final() with { ReadId = Guid.Empty }).ShouldHaveValidationErrorFor(c => c.ReadId);
        _validator.TestValidate(Final() with { Last = null }).ShouldHaveValidationErrorFor(c => c.Last);
        _validator.TestValidate(Final() with { Records = null }).ShouldHaveValidationErrorFor(c => c.Records);
        _validator.TestValidate(Final() with { Kind = null }).ShouldHaveValidationErrorFor(c => c.Kind);
        _validator.TestValidate(Final() with { Kind = "snapshot" }).ShouldHaveValidationErrorFor(c => c.Kind);
        _validator.TestValidate(Final() with { Kind = "1" }).ShouldHaveValidationErrorFor(c => c.Kind);
    }

    [Fact]
    public void A_record_names_its_product_and_its_quantity()
    {
        _validator
            .TestValidate(Final() with { Records = [new StockRecord(Guid.Empty, "A", 1)] })
            .ShouldHaveValidationErrorFor("Records[0].ProductId");
        _validator
            .TestValidate(Final() with { Records = [new StockRecord(Guid.CreateVersion7(), "A", null)] })
            .ShouldHaveValidationErrorFor("Records[0].OnHand");
        _validator
            .TestValidate(Final() with { Records = [null!] })
            .ShouldHaveValidationErrorFor("Records[0]");
    }

    [Fact]
    public void A_page_over_either_bound_is_refused()
    {
        StockRecord record = new(Guid.Empty, "A", null);

        _validator
            .TestValidate(Final() with { Records = [.. Enumerable.Repeat(record, ImportStockCommand.MaxRecords + 1)] })
            .ShouldHaveValidationErrorFor(c => c.Records)
            .Only();
        _validator
            .TestValidate(
                Final() with
                {
                    SettledOrderIds =
                    [
                        .. Enumerable.Repeat(Guid.Empty, ImportStockCommand.MaxSettledOrders + 1)
                    ]
                })
            .ShouldHaveValidationErrorFor(c => c.SettledOrderIds)
            .Only();
    }

    [Fact]
    public void A_record_the_ledger_can_hold_is_not_refused()
    {
        StockRefusals.Of(StockBatch.NoBatch, 0, null, null).ShouldBeNull();
        StockRefusals.Of(new string('b', StockBatch.MaxBatchCodeLength), 1.125m, At, At).ShouldBeNull();
        StockRefusals.Of("A", StockBatch.MaxOnHand, null, At).ShouldBeNull("a margin with no printed expiry stands");
    }

    [Fact]
    public void A_record_it_cannot_hold_is_refused_with_its_reason()
    {
        StockRefusals.Of("A", -0.001m, null, null).ShouldBe(StockRefusals.QuantityNegative);
        StockRefusals.Of("A", 1.0001m, null, null).ShouldBe(StockRefusals.QuantityTooFine);
        StockRefusals.Of("A", StockBatch.MaxOnHand + 1, null, null).ShouldBe(StockRefusals.QuantityTooLarge);
        StockRefusals
            .Of(new string('b', StockBatch.MaxBatchCodeLength + 1), 1, null, null)
            .ShouldBe(StockRefusals.BatchCodeTooLong);
        StockRefusals.Of("A", 1, At, null).ShouldBe(StockRefusals.SellablePastExpiry);
        StockRefusals.Of("A", 1, At, At.AddTicks(1)).ShouldBe(StockRefusals.SellablePastExpiry);
    }
}
