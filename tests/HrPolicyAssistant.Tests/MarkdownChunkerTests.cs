using HrPolicyAssistant.Core.Chunking;

namespace HrPolicyAssistant.Tests;

public class MarkdownChunkerTests
{
    private static MarkdownChunker Chunker(int max = 50, int overlap = 8, int min = 10) =>
        new(new WordTokenCounter(), new ChunkingOptions { MaxTokens = max, OverlapTokens = overlap, MinTokens = min });

    private static string Words(int n, string word = "lorem") => string.Join(' ', Enumerable.Repeat(word, n));

    [Fact]
    public void Empty_input_produces_no_chunks()
    {
        Assert.Empty(Chunker().Chunk("   "));
    }

    [Fact]
    public void Tracks_page_numbers_across_page_breaks()
    {
        var md = $"# Policy\n\n{Words(30, "first")}\n\n<!-- PageBreak -->\n\n## Section two\n\n{Words(30, "second")}";

        var chunks = Chunker().Chunk(md);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(1, chunks[0].PageStart);
        Assert.Equal(2, chunks[1].PageStart);
        Assert.Contains("second", chunks[1].Content);
    }

    [Fact]
    public void Starts_a_new_chunk_at_a_heading_and_records_the_heading_path()
    {
        var md = $"# Vacation Policy\n\n## Entitlement\n\n{Words(20, "days")}\n\n## Carry-over\n\n{Words(20, "carry")}";

        var chunks = Chunker().Chunk(md);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("Vacation Policy > Entitlement", chunks[0].SectionHeading);
        Assert.Equal("Vacation Policy > Carry-over", chunks[1].SectionHeading);
        Assert.StartsWith("## Carry-over", chunks[1].Content);
        Assert.DoesNotContain("carry", chunks[0].Content);
    }

    [Fact]
    public void Merges_sections_smaller_than_min_tokens()
    {
        var md = "## A\n\ntiny text\n\n## B\n\nalso tiny\n\n## C\n\n" + Words(20);

        var chunks = Chunker(min: 10).Chunk(md);

        Assert.Single(chunks);
        Assert.Contains("## B", chunks[0].Content);
        Assert.Equal("A; B; C", chunks[0].SectionHeading);
    }

    [Fact]
    public void Never_exceeds_max_tokens_for_long_sections_and_repeats_overlap()
    {
        var paragraphs = Enumerable.Range(1, 12).Select(i => $"Paragraph {i} " + Words(8, $"w{i}"));
        var md = "## Long section\n\n" + string.Join("\n\n", paragraphs);

        var chunks = Chunker(max: 50, overlap: 12).Chunk(md);
        var counter = new WordTokenCounter();

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(counter.Count(c.Content) <= 50 + 3, $"chunk {c.Index} has {counter.Count(c.Content)} tokens"));

        // The last paragraph of chunk N is repeated at the start of chunk N+1.
        var lastParagraphOfFirst = chunks[0].Content.Split("\n\n")[^1];
        Assert.StartsWith(lastParagraphOfFirst, chunks[1].Content);
    }

    [Fact]
    public void Splits_a_single_oversized_paragraph_by_sentences()
    {
        var sentences = Enumerable.Range(1, 10).Select(i => $"Sentence number {i} has exactly eight words here.");
        var md = "## Rules\n\n" + string.Join(' ', sentences);

        var chunks = Chunker(max: 30, overlap: 0).Chunk(md);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(new WordTokenCounter().Count(c.Content) <= 32));
        Assert.Contains("Sentence number 10", string.Join(' ', chunks.Select(c => c.Content)));
    }

    [Fact]
    public void Strips_document_intelligence_comments_but_keeps_text()
    {
        var md = "<!-- PageHeader=\"Northwind Labs\" -->\n# Title\n\n<!-- PageNumber=\"1\" -->\nBody text " + Words(12);

        var chunk = Assert.Single(Chunker().Chunk(md));

        Assert.DoesNotContain("<!--", chunk.Content);
        Assert.Contains("Body text", chunk.Content);
    }

    [Fact]
    public void Chunk_indexes_are_sequential()
    {
        var md = string.Join("\n\n", Enumerable.Range(1, 6).Select(i => $"## S{i}\n\n{Words(25)}"));

        var chunks = Chunker().Chunk(md);

        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.Index));
    }

    [Fact]
    public void Rejects_overlap_that_is_too_large()
    {
        Assert.Throws<ArgumentException>(() =>
            new MarkdownChunker(new WordTokenCounter(), new ChunkingOptions { MaxTokens = 100, OverlapTokens = 60 }));
    }
}
