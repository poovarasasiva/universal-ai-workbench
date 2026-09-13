using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AbandonedWorkflowRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Abandoned",
                table: "WorkflowExecutions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Backfills rows the reconciler closed before this column existed.
            //
            // Matching on the error text is not how one would normally identify rows, and it is
            // the only signal these rows have: the reconciler wrote that exact sentence and
            // nothing else does. The alternative is leaving them reporting a duration of several
            // hours, which is the bug this column exists to fix, on the very rows that revealed
            // it. The LIKE is anchored so a run whose own error merely quotes the phrase cannot
            // match.
            migrationBuilder.Sql(
                """
                UPDATE "WorkflowExecutions"
                SET "Abandoned" = true
                WHERE "Status" = 4
                  AND "Error" LIKE 'The run did not finish and its process is no longer active.%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Abandoned",
                table: "WorkflowExecutions");
        }
    }
}
