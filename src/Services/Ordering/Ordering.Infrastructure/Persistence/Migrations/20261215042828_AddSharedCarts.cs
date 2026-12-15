using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>A row a share link, a row a returned copy, and on a customer's cart the link it copies (ADR-355).
/// </summary>
public partial class AddSharedCarts : Migration
{
    private static readonly string[] SenderAndReturnedAt = ["Sender", "ReturnedAt"];

    private static readonly string[] LinkAndRecipient = ["SharedCartToken", "Recipient"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "SharedCartToken",
            schema: "ordering",
            table: "Carts",
            type: "binary(32)",
            fixedLength: true,
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "SharedCarts",
            schema: "ordering",
            columns: table => new
            {
                SharedCartToken = table.Column<byte[]>(
                    type: "binary(32)",
                    fixedLength: true,
                    maxLength: 32,
                    nullable: false),
                Sender = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Lines = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_SharedCarts", x => x.SharedCartToken));

        migrationBuilder.CreateIndex(
            name: "IX_SharedCarts_Sender",
            schema: "ordering",
            table: "SharedCarts",
            column: "Sender");

        migrationBuilder.CreateIndex(
            name: "IX_SharedCarts_ExpiresAt",
            schema: "ordering",
            table: "SharedCarts",
            column: "ExpiresAt");

        migrationBuilder.CreateTable(
            name: "ReturnedCarts",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SharedCartToken = table.Column<byte[]>(
                    type: "binary(32)",
                    fixedLength: true,
                    maxLength: 32,
                    nullable: false),
                Sender = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Recipient = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CopyChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Differences = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ReturnedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ReturnedCarts", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ReturnedCarts_SharedCartToken_Recipient",
            schema: "ordering",
            table: "ReturnedCarts",
            columns: LinkAndRecipient,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ReturnedCarts_Sender_ReturnedAt",
            schema: "ordering",
            table: "ReturnedCarts",
            columns: SenderAndReturnedAt);

        migrationBuilder.CreateIndex(
            name: "IX_ReturnedCarts_Recipient",
            schema: "ordering",
            table: "ReturnedCarts",
            column: "Recipient");

        migrationBuilder.CreateIndex(
            name: "IX_ReturnedCarts_ReturnedAt",
            schema: "ordering",
            table: "ReturnedCarts",
            column: "ReturnedAt");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ReturnedCarts",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "SharedCarts",
            schema: "ordering");

        migrationBuilder.DropColumn(
            name: "SharedCartToken",
            schema: "ordering",
            table: "Carts");
    }
}
