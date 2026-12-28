using Microsoft.EntityFrameworkCore.Migrations;

namespace Payments.Infrastructure.Persistence.Migrations;

/// <summary>The operator who asked for a refund over HTTP.</summary>
/// <remarks>Null in a row of the release before (§7.4), and in one the bus asked for.</remarks>
public partial class AddRefundRequestedBy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RequestedBy",
            schema: "payments",
            table: "Refunds",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RequestedBy",
            schema: "payments",
            table: "Refunds");
    }
}
