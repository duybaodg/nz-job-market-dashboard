using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Round25CompressRawJobPages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Round 25 (P1): text -> bytea. convert_to is required because
            // PostgreSQL has no implicit text::bytea cast; the bytes written
            // here are plain UTF-8 and the startup compression pass gzips them
            // in bounded batches. A single ALTER rewrites the table once.
            migrationBuilder.Sql(
                """
                ALTER TABLE raw_job_pages
                    ALTER COLUMN raw_html TYPE bytea USING convert_to(raw_html, 'UTF8'),
                    ALTER COLUMN markdown TYPE bytea USING convert_to(markdown, 'UTF8');
                """);

            migrationBuilder.AddColumn<bool>(
                name: "markdown_compressed",
                table: "raw_job_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "raw_html_compressed",
                table: "raw_job_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "markdown_compressed",
                table: "raw_job_pages");

            migrationBuilder.DropColumn(
                name: "raw_html_compressed",
                table: "raw_job_pages");

            // Down is structurally reversible while the columns still hold
            // plain UTF-8. Once the compression backfill has gzipped rows,
            // SQL cannot inflate them; fail closed with a clear message instead
            // of writing corrupt text. A rollback after backfill must first
            // restore the table from a dump (or run a decompression helper).
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM raw_job_pages
                        WHERE (raw_html IS NOT NULL AND substring(raw_html FROM 1 FOR 2) = '\x1f8b'::bytea)
                           OR (markdown IS NOT NULL AND substring(markdown FROM 1 FOR 2) = '\x1f8b'::bytea)
                    ) THEN
                        RAISE EXCEPTION 'Round 25 rollback requires decompressing raw_job_pages first';
                    END IF;
                END $$;

                ALTER TABLE raw_job_pages
                    ALTER COLUMN raw_html TYPE text USING convert_from(raw_html, 'UTF8'),
                    ALTER COLUMN markdown TYPE text USING convert_from(markdown, 'UTF8');
                """);
        }
    }
}
