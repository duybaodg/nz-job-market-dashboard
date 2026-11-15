using System.Text;
using Application.Jobs;
using Application.Storage;
using Domain.Entities;
using FluentAssertions;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Conversions;
using Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Application.Tests;

public sealed class RawPageStorageTests
{
    [Fact]
    public void Gzip_roundtrip_preserves_html_and_markdown()
    {
        const string html = "<html><body><h1>Senior Data Engineer — Auckland</h1><p>React &amp; .NET</p></body></html>";
        const string markdown = "# Senior Data Engineer\n\nUse **C#**, PostgreSQL and React.\n";

        var compressedHtml = RawPageContentCodec.CompressHtml(html);
        var compressedMarkdown = RawPageContentCodec.CompressMarkdown(markdown);

        compressedHtml.Should().NotBeNull();
        RawPageContentCodec.IsGzip(compressedHtml!).Should().BeTrue();
        compressedMarkdown.Should().NotBeNull();
        RawPageContentCodec.IsGzip(compressedMarkdown!).Should().BeTrue();

        RawPageContentCodec.Decompress(compressedHtml).Should().Be(html);
        RawPageContentCodec.Decompress(compressedMarkdown).Should().Be(markdown);
    }

    [Fact]
    public void Legacy_plain_utf8_bytes_are_still_readable()
    {
        // The migration leaves rows as plain UTF-8 until the backfill reaches
        // them. The read path must keep serving those rows.
        var legacy = Encoding.UTF8.GetBytes("<html><body>legacy row</body></html>");

        RawPageContentCodec.IsGzip(legacy).Should().BeFalse();
        RawPageContentCodec.Decompress(legacy).Should().Be("<html><body>legacy row</body></html>");
    }

    [Fact]
    public void Empty_and_null_values_roundtrip()
    {
        RawPageContentCodec.CompressHtml(null).Should().BeNull();
        RawPageContentCodec.CompressMarkdown(null).Should().BeNull();
        RawPageContentCodec.CompressHtml(string.Empty).Should().BeEmpty();
        RawPageContentCodec.Decompress([]).Should().BeEmpty();
        RawPageContentCodec.Decompress(null).Should().BeNull();
    }

    [Fact]
    public void Inline_data_uris_are_omitted_with_a_deterministic_marker()
    {
        var payload = new string('A', RawPageContentCodec.MinOmittedDataUriChars + 1_000);
        var html = $"<html><img src=\"data:image/png;base64,{payload}\"><p>Role body</p></html>";

        var compressed = RawPageContentCodec.CompressHtml(html);
        var stored = RawPageContentCodec.Decompress(compressed);

        stored.Should().Contain("data:image/png;base64,[omitted 1512 base64 chars]");
        stored.Should().Contain("<p>Role body</p>");
        stored.Should().NotContain(payload);
        // A second pass sees no large URI and must not change the text again.
        RawPageContentCodec.StripInlineDataUris(stored).Should().Be(stored);
    }

    [Fact]
    public void Small_inline_data_uris_are_left_alone()
    {
        const string html = "<img src=\"data:image/png;base64,AAAA\">";

        RawPageContentCodec.StripInlineDataUris(html).Should().Be(html);
    }

    [Fact]
    public void Value_converters_write_gzip_and_read_the_original_string()
    {
        var htmlConverter = new RawHtmlGzipConverter();
        var markdownConverter = new MarkdownGzipConverter();

        var htmlBytes = (byte[]?)htmlConverter.ConvertToProvider("<html>hello</html>");
        var markdownBytes = (byte[]?)markdownConverter.ConvertToProvider("# hello");

        htmlBytes.Should().NotBeNull();
        RawPageContentCodec.IsGzip(htmlBytes!).Should().BeTrue();
        markdownBytes.Should().NotBeNull();
        RawPageContentCodec.IsGzip(markdownBytes!).Should().BeTrue();

        htmlConverter.ConvertFromProvider(htmlBytes).Should().Be("<html>hello</html>");
        markdownConverter.ConvertFromProvider(markdownBytes).Should().Be("# hello");
    }

    [Fact]
    public async Task Backfill_flags_legacy_rows_and_second_run_is_a_noop()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
        var first = CreatePage("https://example.com/one", "<html>one</html>", "one", now);
        var second = CreatePage("https://example.com/two", "<html>two</html>", null, now.AddMinutes(1));
        dbContext.RawJobPages.AddRange(first, second);
        await dbContext.SaveChangesAsync();

        // EF's in-memory provider does not exercise the physical converter, so
        // explicitly start from the state the migration leaves behind.
        first.RawHtmlCompressed = false;
        first.MarkdownCompressed = false;
        second.RawHtmlCompressed = false;
        second.MarkdownCompressed = false;
        await dbContext.SaveChangesAsync();

        var service = new RawPageCompressionService(dbContext);

        var firstRun = await service.RunAsync(CancellationToken.None);

        firstRun.HtmlRowsCompressed.Should().Be(2);
        firstRun.MarkdownRowsCompressed.Should().Be(1);
        dbContext.RawJobPages.Should().OnlyContain(page => page.RawHtmlCompressed);
        dbContext.RawJobPages.Single(page => page.Markdown != null).MarkdownCompressed.Should().BeTrue();

        var secondRun = await service.RunAsync(CancellationToken.None);

        secondRun.Should().Be(RawPageCompressionResult.Empty);
        secondRun.TotalRowsCompressed.Should().Be(0);
    }

    [Fact]
    public async Task Backfill_skips_rows_the_write_path_already_compressed()
    {
        await using var dbContext = CreateDbContext();
        var page = CreatePage("https://example.com/new", "<html>new</html>", "# new", DateTime.UtcNow);
        page.RawHtmlCompressed = true;
        page.MarkdownCompressed = true;
        dbContext.RawJobPages.Add(page);
        await dbContext.SaveChangesAsync();

        var result = await new RawPageCompressionService(dbContext).RunAsync(CancellationToken.None);

        result.Should().Be(RawPageCompressionResult.Empty);
    }

    [Fact]
    public void Migration_up_uses_convert_to_and_down_is_guarded()
    {
        var migration = new TestableRound25Migration();

        var upBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        migration.ApplyUp(upBuilder);
        var upSql = string.Join("\n", upBuilder.Operations.OfType<SqlOperation>().Select(operation => operation.Sql));
        upSql.Should().Contain("convert_to(raw_html, 'UTF8')");
        upSql.Should().Contain("raw_html TYPE bytea");
        upBuilder.Operations.OfType<AddColumnOperation>().Select(operation => operation.Name)
            .Should().Contain(new[] { "raw_html_compressed", "markdown_compressed" });

        var downBuilder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        migration.ApplyDown(downBuilder);
        var downSql = string.Join("\n", downBuilder.Operations.OfType<SqlOperation>().Select(operation => operation.Sql));
        downSql.Should().Contain("convert_from(raw_html, 'UTF8')");
        downSql.Should().Contain("requires decompressing raw_job_pages first");
        downBuilder.Operations.OfType<DropColumnOperation>().Select(operation => operation.Name)
            .Should().Contain(new[] { "raw_html_compressed", "markdown_compressed" });
    }

    private static RawJobPage CreatePage(string url, string? html, string? markdown, DateTime crawledAt) => new()
    {
        Id = Guid.NewGuid(),
        Source = "Test",
        Url = url,
        RawHtml = html,
        Markdown = markdown,
        CrawledAt = crawledAt
    };

    private static ApplicationDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var dbContext = new ApplicationDbContext(options);
        dbContext.Database.EnsureCreated();
        return dbContext;
    }

    private sealed class TestableRound25Migration : Round25CompressRawJobPages
    {
        public void ApplyUp(MigrationBuilder migrationBuilder) => Up(migrationBuilder);

        public void ApplyDown(MigrationBuilder migrationBuilder) => Down(migrationBuilder);
    }
}
