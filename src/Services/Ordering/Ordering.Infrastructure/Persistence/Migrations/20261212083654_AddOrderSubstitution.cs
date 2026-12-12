using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>What an order's customer said of a product they did not order, and the line a substitute was packed in
/// place of (ADR-334).</summary>
/// <remarks>The default answers for every row before it and for each one the release beside this inserts: no customer
/// was asked, so none has agreed (§7.4).</remarks>
public partial class AddOrderSubstitution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Substitution",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Refuse");

        migrationBuilder.AddColumn<Guid>(
            name: "ReplacesLineId",
            schema: "ordering",
            table: "OrderLines",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Substitution",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ReplacesLineId",
            schema: "ordering",
            table: "OrderLines");
    }
}
