using Application.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Infrastructure.Persistence.Conversions;

/// <summary>
/// Round 25 (P1): map the string <see cref="Domain.Entities.RawJobPage.RawHtml"/>
/// property onto a gzip <c>bytea</c> column. Inline data URIs are omitted by
/// the codec; every other byte is preserved.
/// </summary>
public sealed class RawHtmlGzipConverter : ValueConverter<string?, byte[]?>
{
    public RawHtmlGzipConverter()
        : base(
            value => RawPageContentCodec.CompressHtml(value),
            value => RawPageContentCodec.Decompress(value))
    {
    }
}

/// <summary>Round 25 (P1): the same lossless gzip mapping for markdown.</summary>
public sealed class MarkdownGzipConverter : ValueConverter<string?, byte[]?>
{
    public MarkdownGzipConverter()
        : base(
            value => RawPageContentCodec.CompressMarkdown(value),
            value => RawPageContentCodec.Decompress(value))
    {
    }
}
