using System.Text;
using System.Text.RegularExpressions;

namespace HrPolicyAssistant.Core.Chunking;

public sealed class ChunkingOptions
{
    /// <summary>Upper bound per chunk. ~500 tokens keeps one policy rule per chunk while leaving room for 5 chunks in the prompt.</summary>
    public int MaxTokens { get; set; } = 512;

    /// <summary>Tail of the previous chunk repeated at the start of the next one when a section is split by size.</summary>
    public int OverlapTokens { get; set; } = 64;

    /// <summary>Sections smaller than this are merged with the next section instead of becoming tiny chunks.</summary>
    public int MinTokens { get; set; } = 80;
}

public sealed record TextChunk(
    int Index,
    string Content,
    int PageStart,
    int PageEnd,
    string? SectionHeading,
    int TokenCount);

/// <summary>
/// Structure-aware chunker for the Markdown produced by Document Intelligence (prebuilt-layout, markdown output).
///
/// Strategy:
///  1. Split by &lt;!-- PageBreak --&gt; to keep page numbers for citations.
///  2. Parse into blocks (headings, paragraphs, tables); remember the heading path ("Leave &gt; Carry-over").
///  3. Pack blocks into chunks: start a new chunk at a heading (section boundary) or when MaxTokens would be exceeded.
///     Size-based splits repeat a small overlap; heading-based splits don't (a new section is a clean boundary).
///  4. Blocks larger than MaxTokens are split by lines, then sentences, then words.
/// </summary>
public sealed partial class MarkdownChunker
{
    private const string PageBreakMarker = "<!-- PageBreak -->";

    private readonly ITokenCounter _tokens;
    private readonly ChunkingOptions _options;

    public MarkdownChunker(ITokenCounter tokens, ChunkingOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxTokens, 16);
        ArgumentOutOfRangeException.ThrowIfNegative(options.OverlapTokens);
        if (options.OverlapTokens >= options.MaxTokens / 2)
        {
            throw new ArgumentException("OverlapTokens must be less than half of MaxTokens.", nameof(options));
        }

        _tokens = tokens;
        _options = options;
    }

    public IReadOnlyList<TextChunk> Chunk(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var blocks = ParseBlocks(markdown);
        var expanded = blocks.SelectMany(SplitOversized).ToList();
        return Pack(expanded);
    }

    internal sealed record Block(string Text, int Page, string? HeadingPath, bool IsHeading, int Tokens);

    internal List<Block> ParseBlocks(string markdown)
    {
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var pages = normalized.Split(PageBreakMarker);
        var headings = new string?[7]; // index = heading level 1..6
        var blocks = new List<Block>();
        var buffer = new StringBuilder();

        for (var pageIndex = 0; pageIndex < pages.Length; pageIndex++)
        {
            var pageNumber = pageIndex + 1;
            var pageText = HtmlComment().Replace(pages[pageIndex], string.Empty);

            foreach (var rawLine in pageText.Split('\n'))
            {
                var line = rawLine.TrimEnd();
                var heading = HeadingLine().Match(line);

                if (heading.Success)
                {
                    FlushParagraph(pageNumber);
                    var level = heading.Groups[1].Value.Length;
                    headings[level] = heading.Groups[2].Value.Trim();
                    for (var deeper = level + 1; deeper < headings.Length; deeper++)
                    {
                        headings[deeper] = null;
                    }

                    var headingText = line.Trim();
                    blocks.Add(new Block(headingText, pageNumber, HeadingPath(), IsHeading: true, _tokens.Count(headingText)));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    FlushParagraph(pageNumber);
                    continue;
                }

                buffer.Append(line).Append('\n');
            }

            // A paragraph that continues on the next page is attributed to the page where it starts.
            FlushParagraph(pageNumber);
        }

        return blocks;

        void FlushParagraph(int page)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            var text = buffer.ToString().Trim();
            buffer.Clear();
            if (text.Length > 0)
            {
                blocks.Add(new Block(text, page, HeadingPath(), IsHeading: false, _tokens.Count(text)));
            }
        }

        string? HeadingPath()
        {
            var parts = headings.Where(h => !string.IsNullOrEmpty(h)).ToArray();
            return parts.Length == 0 ? null : string.Join(" > ", parts);
        }
    }

    private IEnumerable<Block> SplitOversized(Block block)
    {
        if (block.Tokens <= _options.MaxTokens)
        {
            yield return block;
            yield break;
        }

        foreach (var piece in SplitText(block.Text))
        {
            yield return block with { Text = piece, Tokens = _tokens.Count(piece), IsHeading = false };
        }
    }

    /// <summary>Greedy grouping of the finest-necessary units (lines → sentences → words) under MaxTokens.</summary>
    private IEnumerable<string> SplitText(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] units;
        string separator;

        if (lines.Length > 1)
        {
            (units, separator) = (lines, "\n");
        }
        else
        {
            var sentences = SentenceBoundary().Split(text).Where(s => s.Length > 0).ToArray();
            (units, separator) = sentences.Length > 1
                ? (sentences, " ")
                : (text.Split(' ', StringSplitOptions.RemoveEmptyEntries), " ");
        }

        var current = new StringBuilder();
        var currentTokens = 0;

        foreach (var unit in units)
        {
            var unitTokens = _tokens.Count(unit);

            if (unitTokens > _options.MaxTokens && units.Length > 1)
            {
                // A single line/sentence is still too long: flush and recurse into it.
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                    currentTokens = 0;
                }

                foreach (var sub in SplitText(unit))
                {
                    yield return sub;
                }

                continue;
            }

            if (currentTokens + unitTokens > _options.MaxTokens && current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
                currentTokens = 0;
            }

            if (current.Length > 0)
            {
                current.Append(separator);
            }

            current.Append(unit);
            currentTokens += unitTokens;
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private List<TextChunk> Pack(List<Block> blocks)
    {
        var chunks = new List<TextChunk>();
        var current = new List<Block>();
        var currentTokens = 0;
        var overlapCount = 0; // number of leading blocks in `current` carried over from the previous chunk

        foreach (var block in blocks)
        {
            // Only "fresh" body text counts: never emit a chunk that is just carried-over overlap or bare headings
            // (a heading is kept glued to the text that follows it, even if that makes the chunk slightly larger).
            var hasFreshBody = current.Skip(overlapCount).Any(b => !b.IsHeading);
            var newContentTokens = currentTokens - current.Take(overlapCount).Sum(b => b.Tokens);
            var sectionBoundary = block.IsHeading && hasFreshBody && newContentTokens >= _options.MinTokens;
            var overflow = hasFreshBody && currentTokens + block.Tokens > _options.MaxTokens;

            if (sectionBoundary || overflow)
            {
                Emit(current, overlapCount);

                if (overflow && !block.IsHeading)
                {
                    current = TakeOverlap(current, maxTokens: Math.Min(_options.OverlapTokens, _options.MaxTokens - block.Tokens));
                    overlapCount = current.Count;
                }
                else
                {
                    current = [];
                    overlapCount = 0;
                }

                currentTokens = current.Sum(b => b.Tokens);
            }

            current.Add(block);
            currentTokens += block.Tokens;
        }

        if (current.Skip(overlapCount).Any(b => !b.IsHeading))
        {
            Emit(current, overlapCount);
        }

        return chunks;

        void Emit(List<Block> parts, int overlap)
        {
            var fresh = parts.Skip(overlap).ToList();
            if (fresh.Count == 0 || fresh.All(b => b.IsHeading))
            {
                return;
            }

            var content = string.Join("\n\n", parts.Select(b => b.Text));
            chunks.Add(new TextChunk(
                Index: chunks.Count,
                Content: content,
                PageStart: parts[0].Page,
                PageEnd: parts[^1].Page,
                SectionHeading: DescribeSections(fresh),
                TokenCount: parts.Sum(b => b.Tokens)));
        }
    }

    /// <summary>
    /// "Policy &gt; 3. Accrual" for a single section; "Policy &gt; 3. Accrual; 4. Requesting leave" when small
    /// sections were merged — so the citation and the embedding header name every section in the chunk.
    /// </summary>
    private static string? DescribeSections(IEnumerable<Block> blocks)
    {
        var paths = blocks
            .Where(b => !b.IsHeading && b.HeadingPath is not null)
            .Select(b => b.HeadingPath!)
            .Distinct()
            .ToList();

        if (paths.Count <= 1)
        {
            return paths.FirstOrDefault();
        }

        var rest = paths.Skip(1).Select(p => p[(p.LastIndexOf(" > ", StringComparison.Ordinal) + 1)..].TrimStart('>', ' '));
        return string.Join("; ", rest.Prepend(paths[0]));
    }

    private static List<Block> TakeOverlap(List<Block> blocks, int maxTokens)
    {
        var overlap = new List<Block>();
        var total = 0;

        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var block = blocks[i];
            if (block.IsHeading || total + block.Tokens > maxTokens)
            {
                break;
            }

            overlap.Insert(0, block);
            total += block.Tokens;
        }

        return overlap;
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"(?<=[.!?…])\s+(?=[\p{Lu}\d""«(])")]
    private static partial Regex SentenceBoundary();
}
