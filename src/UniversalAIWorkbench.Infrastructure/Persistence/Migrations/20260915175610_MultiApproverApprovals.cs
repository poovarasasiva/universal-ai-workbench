using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MultiApproverApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ApprovalsRequired",
                table: "Approvals",
                type: "integer",
                nullable: false,
                // One, not zero. A backfilled 0 would make "approvals recorded >= approvals
                // required" true before anybody had decided anything.
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "ApproverRole",
                table: "Approvals",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedBy",
                table: "Approvals",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            // Backfilled from the run that raised each approval, because separation of duty
            // compares the decider against this column. Left empty, no decider's id could ever
            // match it, and every approval pending at upgrade time would silently permit the
            // person who requested it to approve it - the one case the check exists for.
            migrationBuilder.Sql("""
                UPDATE "Approvals" a
                SET "RequestedBy" = w."RequestedBy"
                FROM "WorkflowExecutions" w
                WHERE w."Id" = a."WorkflowExecutionId"
                  AND a."RequestedBy" = '';
                """);

            migrationBuilder.CreateTable(
                name: "ApprovalVotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovalId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Approved = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalVotes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalVotes_ApprovalId_DecidedBy",
                table: "ApprovalVotes",
                columns: new[] { "ApprovalId", "DecidedBy" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApprovalVotes");

            migrationBuilder.DropColumn(
                name: "ApprovalsRequired",
                table: "Approvals");

            migrationBuilder.DropColumn(
                name: "ApproverRole",
                table: "Approvals");

            migrationBuilder.DropColumn(
                name: "RequestedBy",
                table: "Approvals");
        }
    }
}
