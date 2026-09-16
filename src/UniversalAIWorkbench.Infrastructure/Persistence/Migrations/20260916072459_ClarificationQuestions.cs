using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClarificationQuestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Answer",
                table: "WorkflowExecutions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AnsweredAt",
                table: "WorkflowExecutions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AnsweredBy",
                table: "WorkflowExecutions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingQuestion",
                table: "WorkflowExecutions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Answer",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "AnsweredAt",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "AnsweredBy",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "PendingQuestion",
                table: "WorkflowExecutions");
        }
    }
}
