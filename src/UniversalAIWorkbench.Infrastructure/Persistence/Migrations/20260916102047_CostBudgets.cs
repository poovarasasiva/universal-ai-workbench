using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CostBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_TokenUsage",
                table: "TokenUsage");

            migrationBuilder.AddColumn<string>(
                name: "UserId",
                table: "TokenUsage",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "Cost",
                table: "TokenUsage",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddPrimaryKey(
                name: "PK_TokenUsage",
                table: "TokenUsage",
                columns: new[] { "TenantId", "UserId", "UsageDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_TokenUsage",
                table: "TokenUsage");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "TokenUsage");

            migrationBuilder.DropColumn(
                name: "Cost",
                table: "TokenUsage");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TokenUsage",
                table: "TokenUsage",
                columns: new[] { "TenantId", "UsageDate" });
        }
    }
}
