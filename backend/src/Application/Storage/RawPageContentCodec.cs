using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Application.Storage;

/// <summary>
/// Round 25 (P1): the storage codec for the two large text columns on
/// <c>raw_job_pages</c>. Both columns are stored as gzip-compressed UTF-8
/// bytes; the public entity properties stay strings so no debug/consumer code
/// has to know that the physical representation changed.
///
/// The read path accepts both gzip payloads and legacy plain UTF-8 bytes. That
/// makes the migration and the bounded backfill reversible and lets the API
/// keep serving rows that the worker has not reached yet.
///
/// Inline <c>data:</c> URIs (the crawler captures whole pages, and several
/// boards embed multi-megabyte base64 images and scripts in the HTML) are
/// replaced with a deterministic marker before compression. They are not job
/// content, no consumer reads them, and base64 payloads are effectively
/// incompressible: without this step the table cannot reach the Round 25
/// storage bound no matter which lossless compressor is used. The marker keeps
/// the MIME type and the omitted payload length so a debugging reader can see
/// that a URI was present.
/// </summary>
public static partial class RawPageContentCodec
{
    /// <summary>Base64 payloads shorter than this are kept verbatim.</summary>
    public const int MinOmittedDataUriChars = 512;

    private const byte GzipMagic0 = 0x1f;
    private const byte GzipMagic1 = 0x8b;

    /// <summary>
    /// True when the bytes look like a gzip stream. Used by the read path and
    /// by operational checks that must find rows the backfill has not reached.
    /// </summary>
    public static bool IsGzip(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 2 && bytes[0] == GzipMagic0 && bytes[1] == GzipMagic1;

    public static byte[]? CompressHtml(string? html) =>
        html is null ? null : Compress(StripInlineDataUris(html));

    public static byte[]? CompressMarkdown(string? markdown) =>
        markdown is null ? null : Compress(markdown);

    /// <summary>
    /// Decode a stored payload. Gzip bytes are inflated; anything else is
    /// treated as legacy UTF-8 text (the state the migration leaves behind
    /// before the backfill has compressed a row).
    /// </summary>
    public static string? Decompress(byte[]? bytes)
    {
        if (bytes is null)
        {
            return null;
        }

        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        if (IsGzip(bytes))
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Replace large inline base64 data URIs with a marker. The replacement is
    /// idempotent (the marker is not a base64 payload) and deterministic, so a
    /// second compression pass is a no-op.
    /// </summary>
    public static string StripInlineDataUris(string html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains(";base64,", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        return InlineDataUriRegex().Replace(html, static match =>
        {
            var payload = match.Groups["payload"].Value;
            if (payload.Length < MinOmittedDataUriChars)
            {
                return match.Value;
            }

            return string.Concat(
                match.Groups["prefix"].Value,
                "[omitted ",
                payload.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                " base64 chars]");
        });
    }

    private static byte[] Compress(string value)
    {
        if (value.Length == 0)
        {
            return [];
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    // data:<mime>[;parameter...];base64,<payload>. The payload class also
    // accepts the URL-safe alphabet even though the crawler writes standard
    // base64; it stops at a quote, bracket or tag delimiter.
    [GeneratedRegex(
        "(?<prefix>data:[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+(?:;[a-zA-Z0-9=.+-]+)*;base64,)(?<payload>[A-Za-z0-9+/=_-]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineDataUriRegex();
}
