using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowStopReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StopReason",
                table: "WorkflowExecutions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Backfills rows that already stopped, from what each one can still tell us.
            //
            // Abandoned is unambiguous: the reconciler set that flag and nothing else does.
            // Rejection is matched on the message the approval endpoint writes, which is the only
            // signal those rows carry - they predate the column. Everything else that failed is
            // recorded as a fault, which is the honest default: we know it stopped badly, and not
            // why, so the reason should not claim more than that.
            migrationBuilder.Sql(
                """
                UPDATE "WorkflowExecutions" SET "StopReason" = 4 WHERE "Abandoned" = true;

                UPDATE "WorkflowExecutions" SET "StopReason" = 2
                WHERE "Status" = 5 AND "Error" LIKE 'The requested action was rejected by a reviewer%';

                UPDATE "WorkflowExecutions" SET "StopReason" = 5
                WHERE "Status" = 4 AND "StopReason" = 0 AND "Abandoned" = false;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StopReason",
                table: "WorkflowExecutions");
        }
    }
}
