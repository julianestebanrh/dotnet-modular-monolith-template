using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModularMonolith.Modules.Certificates.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCertificateConcurrencyToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty: the concurrency token is PostgreSQL's xmin system column, which every
            // table already has and which cannot be created. This migration only records it in the model snapshot.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty: see Up.
        }
    }
}
