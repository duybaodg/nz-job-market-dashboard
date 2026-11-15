using Application.Common;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Jobs;

public sealed record RawPageCompressionResult(int HtmlRowsCompressed, int MarkdownRowsCompressed)
{
    public int TotalRowsCompressed => HtmlRowsCompressed + MarkdownRowsCompressed;

    public static RawPageCompressionResult Empty { get; } = new(0, 0);
}

/// <summary>
/// Round 25 (P1): bounded, idempotent startup repair for the raw-page storage
/// migration.
///
/// The migration changes <c>raw_html</c> and <c>markdown</c> from text to
/// bytea. Existing rows are converted to plain UTF-8 bytes during that rewrite;
/// this pass then gzips them in small batches. Each batch is its own
/// transaction, so a Raspberry Pi never has to rewrite the whole multi-gigabyte
/// table in one transaction, and a crash simply resumes on the next startup.
///
/// New writes already set <see cref="RawJobPage.RawHtmlCompressed"/> /
/// <see cref="RawJobPage.MarkdownCompressed"/>, so they are skipped. The pass
/// is idempotent: when there are no legacy rows the second run performs no
/// updates and reports zero.
/// </summary>
public interface IRawPageCompressionService
{
    Task<RawPageCompressionResult> RunAsync(CancellationToken cancellationToken);
}

public sealed class RawPageCompressionService(
    IApplicationDbContext dbContext,
    ILogger<RawPageCompressionService>? logger = null) : IRawPageCompressionService
{
    /// <summary>
    /// Pages are up to a few megabytes before compression; keeping the batch
    /// small bounds peak memory while still amortising each round-trip.
    /// </summary>
    public const int BatchSize = 20;

    public async Task<RawPageCompressionResult> RunAsync(CancellationToken cancellationToken)
    {
        var htmlCompressed = await CompressHtmlAsync(cancellationToken);
        var markdownCompressed = await CompressMarkdownAsync(cancellationToken);

        if (htmlCompressed + markdownCompressed == 0)
        {
            logger?.LogInformation("Raw page compression: no legacy rows remain; nothing to do.");
        }
        else
        {
            logger?.LogInformation(
                "Raw page compression complete: raw_html={HtmlRows}, markdown={MarkdownRows}.",
                htmlCompressed,
                markdownCompressed);
        }

        return new RawPageCompressionResult(htmlCompressed, markdownCompressed);
    }

    private async Task<int> CompressHtmlAsync(CancellationToken cancellationToken)
    {
        var compressed = 0;
        var batchNumber = 0;

        while (true)
        {
            var batch = await dbContext.RawJobPages
                .Where(page => page.RawHtml != null && !page.RawHtmlCompressed)
                .OrderBy(page => page.CrawledAt)
                .ThenBy(page => page.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            batchNumber++;
            foreach (var page in batch)
            {
                var value = page.RawHtml;
                page.RawHtml = value;
                // The value did not change in memory, but the provider value
                // must be rewritten so the converter emits gzip bytes.
                dbContext.Entry(page).Property(page => page.RawHtml).IsModified = true;
                page.RawHtmlCompressed = true;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ClearChangeTracker();
            compressed += batch.Count;

            if (batchNumber % 10 == 0)
            {
                logger?.LogInformation(
                    "Raw page compression progress: raw_html={Count} rows in {Batches} batches.",
                    compressed,
                    batchNumber);
            }
        }

        return compressed;
    }

    private async Task<int> CompressMarkdownAsync(CancellationToken cancellationToken)
    {
        var compressed = 0;
        var batchNumber = 0;

        while (true)
        {
            var batch = await dbContext.RawJobPages
                .Where(page => page.Markdown != null && !page.MarkdownCompressed)
                .OrderBy(page => page.CrawledAt)
                .ThenBy(page => page.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            batchNumber++;
            foreach (var page in batch)
            {
                var value = page.Markdown;
                page.Markdown = value;
                dbContext.Entry(page).Property(page => page.Markdown).IsModified = true;
                page.MarkdownCompressed = true;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ClearChangeTracker();
            compressed += batch.Count;

            if (batchNumber % 10 == 0)
            {
                logger?.LogInformation(
                    "Raw page compression progress: markdown={Count} rows in {Batches} batches.",
                    compressed,
                    batchNumber);
            }
        }

        return compressed;
    }
}
