using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hanys.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMetricRetentionIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_server_metrics_recorded_at_utc_brin",
                table: "server_metrics",
                column: "recorded_at_utc")
                .Annotation("Npgsql:IndexMethod", "brin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_server_metrics_recorded_at_utc_brin",
                table: "server_metrics");
        }
    }
}
