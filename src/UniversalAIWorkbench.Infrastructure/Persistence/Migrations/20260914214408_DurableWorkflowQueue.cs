using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DurableWorkflowQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "WorkflowExecutions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ClaimedBy",
                table: "WorkflowExecutions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastHeartbeatAt",
                table: "WorkflowExecutions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LeaseExpiresAt",
                table: "WorkflowExecutions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedByRoles",
                table: "WorkflowExecutions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowExecutions_Status_CreatedAt",
                table: "WorkflowExecutions",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowExecutions_Status_CreatedAt",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "ClaimedBy",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "LastHeartbeatAt",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "LeaseExpiresAt",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "RequestedByRoles",
                table: "WorkflowExecutions");
        }
    }
}
