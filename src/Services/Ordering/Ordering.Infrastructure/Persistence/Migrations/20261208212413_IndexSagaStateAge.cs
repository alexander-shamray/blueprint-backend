using Microsoft.EntityFrameworkCore.Migrations;

namespace Ordering.Infrastructure.Persistence.Migrations;

/// <summary>Keys the saga's one index by state and entry, for the stuck-process gauge (ADR-277).</summary>
/// <remarks>
/// Backward compatible with the version before (§7.4): it reads an instance by its key and names neither index.
/// </remarks>
public partial class IndexSagaStateAge : Migration
{
    private const string ByStart = "IX_OrderFulfilmentStates_StartedAt";

    private const string ByStateAge = "IX_OrderFulfilmentStates_CurrentState_StateEnteredAt";

    private static readonly string[] StateAgeKey = ["CurrentState", "StateEnteredAt"];

    private static readonly string[] StateAgeIncluded = ["StartedAt"];

    private static readonly string[] StartIncluded = ["CurrentState"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: ByStart, schema: "ordering", table: "OrderFulfilmentStates");

        migrationBuilder
            .CreateIndex(
                name: ByStateAge,
                schema: "ordering",
                table: "OrderFulfilmentStates",
                columns: StateAgeKey)
            .Annotation("SqlServer:Include", StateAgeIncluded);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: ByStateAge, schema: "ordering", table: "OrderFulfilmentStates");

        migrationBuilder
            .CreateIndex(
                name: ByStart,
                schema: "ordering",
                table: "OrderFulfilmentStates",
                column: "StartedAt")
            .Annotation("SqlServer:Include", StartIncluded);
    }
}
