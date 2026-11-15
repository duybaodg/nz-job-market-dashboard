namespace Domain.Entities;

public sealed class RawJobPage
{
    public Guid Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? RawHtml { get; set; }
    public string? Markdown { get; set; }
    public string? RawJson { get; set; }

    // Round 25 (P1): whether the corresponding text column is already stored
    // as gzip bytes. New writes set these true; the startup backfill uses them
    // to find rows left as plain UTF-8 by the migration and to prove that a
    // second run has nothing left to do.
    public bool RawHtmlCompressed { get; set; }
    public bool MarkdownCompressed { get; set; }

    public DateTime CrawledAt { get; set; }
    public Guid? CrawlRunId { get; set; }
    public CrawlRun? CrawlRun { get; set; }
}
