using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Hanys.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGitHubSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "repository_sync_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    added = table.Column<int>(type: "integer", nullable: false),
                    updated = table.Column<int>(type: "integer", nullable: false),
                    unchanged = table.Column<int>(type: "integer", nullable: false),
                    removed = table.Column<int>(type: "integer", nullable: false),
                    details_refreshed = table.Column<int>(type: "integer", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    rate_limit_remaining = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_repository_sync_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "source_repositories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    github_id = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    full_name = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    html_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    homepage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    primary_language = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    stars = table.Column<int>(type: "integer", nullable: false),
                    forks = table.Column<int>(type: "integer", nullable: false),
                    open_issues = table.Column<int>(type: "integer", nullable: false),
                    size_kilobytes = table.Column<int>(type: "integer", nullable: false),
                    is_fork = table.Column<bool>(type: "boolean", nullable: false),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false),
                    default_branch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    created_on_github_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    pushed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pinned_position = table.Column<int>(type: "integer", nullable: true),
                    first_synced_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_synced_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    details_synced_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    details_pushed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    removed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    commit_activity = table.Column<string>(type: "jsonb", nullable: false),
                    languages = table.Column<string>(type: "jsonb", nullable: false),
                    recent_commits = table.Column<string>(type: "jsonb", nullable: false),
                    topics = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_source_repositories", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_repository_sync_runs_started_at_utc",
                table: "repository_sync_runs",
                column: "started_at_utc",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_source_repositories_github_id",
                table: "source_repositories",
                column: "github_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "repository_sync_runs");

            migrationBuilder.DropTable(
                name: "source_repositories");
        }
    }
}
