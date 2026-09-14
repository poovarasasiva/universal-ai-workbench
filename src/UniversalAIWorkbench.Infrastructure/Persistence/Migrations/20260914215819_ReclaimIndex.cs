using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReclaimIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowExecutions_Status_CreatedAt",
                table: "WorkflowExecutions");

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowExecutions_Status_LeaseExpiresAt_CreatedAt",
                table: "WorkflowExecutions",
                columns: new[] { "Status", "LeaseExpiresAt", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowExecutions_Status_LeaseExpiresAt_CreatedAt",
                table: "WorkflowExecutions");

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowExecutions_Status_CreatedAt",
                table: "WorkflowExecutions",
                columns: new[] { "Status", "CreatedAt" });
        }
    }
}
