using Microsoft.EntityFrameworkCore.Migrations;

namespace Exchange.Infrastructure.Persistence.Migrations;

/// <summary>
/// An import flow's cursor and dates, the one lease on the import, the ERP's products by its own identifier and the
/// journal of refused records (ADR-368).
/// </summary>
public partial class AddImportFlowsAndJournal : Migration
{
    private static readonly string[] JournalOrder = ["FirstSeenAt", "Id"];
    private static readonly string[] RefusalKey = ["Flow", "Subject", "Batch"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ImportFlows",
            schema: "exchange",
            columns: table => new
            {
                Id = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Cursor = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                More = table.Column<bool>(type: "bit", nullable: false),
                Full = table.Column<bool>(type: "bit", nullable: false),
                ReadId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                LastReadAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                FullStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastFullAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                FullRequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                FailingSince = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastFailedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ImportFlows", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ImportLeases",
            schema: "exchange",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false),
                Holder = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LockedUntil = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ImportLeases", x => x.Id);
                table.CheckConstraint("CK_ImportLeases_Id", "[Id] = 1");
            });

        migrationBuilder.CreateTable(
            name: "KnownProducts",
            schema: "exchange",
            columns: table => new
            {
                ExternalId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_BIN2"),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ShelfLifeMarginDays = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnownProducts", x => x.ExternalId);
            });

        migrationBuilder.CreateTable(
            name: "Refusals",
            schema: "exchange",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Flow = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                Subject = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_BIN2"),
                Batch = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_BIN2"),
                Reason = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Message = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                FirstSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                SeenCount = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Refusals", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Refusals_FirstSeenAt_Id",
            schema: "exchange",
            table: "Refusals",
            columns: JournalOrder);

        migrationBuilder.CreateIndex(
            name: "IX_Refusals_Flow_Subject_Batch",
            schema: "exchange",
            table: "Refusals",
            columns: RefusalKey,
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ImportFlows",
            schema: "exchange");

        migrationBuilder.DropTable(
            name: "ImportLeases",
            schema: "exchange");

        migrationBuilder.DropTable(
            name: "KnownProducts",
            schema: "exchange");

        migrationBuilder.DropTable(
            name: "Refusals",
            schema: "exchange");
    }
}
