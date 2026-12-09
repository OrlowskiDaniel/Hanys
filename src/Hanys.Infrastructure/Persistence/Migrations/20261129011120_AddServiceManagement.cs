using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Hanys.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_public",
                table: "service_nodes",
                type: "boolean",
                nullable: false,
                // Every existing node was auto-registered by the metrics poller as a host, and
                // hosts are public (they're already on the live dashboard).
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "service_nodes",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // Existing rows are hosts (see above). An empty string would not map to the enum.
                defaultValue: "Host");

            migrationBuilder.CreateTable(
                name: "service_status_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    service_node_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    to_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_status_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_service_status_changes_service_nodes_service_node_id",
                        column: x => x.service_node_id,
                        principalTable: "service_nodes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_service_status_changes_service_node_id_changed_at_utc",
                table: "service_status_changes",
                columns: new[] { "service_node_id", "changed_at_utc" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_status_changes");

            migrationBuilder.DropColumn(
                name: "is_public",
                table: "service_nodes");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "service_nodes");
        }
    }
}
