using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModularMonolith.Shared.Infrastructure.Auditing.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditOutcome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "outcome",
                schema: "shared",
                table: "audit_logs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "success");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "outcome",
                schema: "shared",
                table: "audit_logs");
        }
    }
}
