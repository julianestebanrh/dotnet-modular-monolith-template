using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxDeadLetter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "dead_lettered_on_utc",
                schema: "certificates",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_outbox_dead_lettered",
                schema: "certificates",
                table: "outbox_messages",
                column: "dead_lettered_on_utc",
                filter: "dead_lettered_on_utc IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_dead_lettered",
                schema: "certificates",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "dead_lettered_on_utc",
                schema: "certificates",
                table: "outbox_messages");
        }
    }
}
