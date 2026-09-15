using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalAIWorkbench.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CapabilityPolicyRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RulesJson",
                table: "CapabilityPolicies",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Existing policies start at 1, not 0. A backfilled 0 would increment to 1 on the next
            // edit and collide with a freshly created policy's 1, so two different rule sets would
            // be recorded in provenance under the same version.
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "CapabilityPolicies",
                type: "integer",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RulesJson",
                table: "CapabilityPolicies");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "CapabilityPolicies");
        }
    }
}
