using System.Diagnostics;
using HrPolicyAssistant.Core.Chunking;
using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Core.Privacy;
using HrPolicyAssistant.Infrastructure.Persistence;
using HrPolicyAssistant.Infrastructure.Search;
using HrPolicyAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Infrastructure.Ingestion;

/// <summary>
/// PDF (blob) → Document Intelligence (markdown) → PII masking → chunks → embeddings → Azure AI Search.
///
/// Idempotent by construction, because Service Bus delivers at-least-once:
///  * chunk keys are deterministic, so a redelivery overwrites the same documents;
///  * stale tail chunks from a previous, longer version are deleted afterwards;
///  * an already-indexed document with the same content hash is skipped.
/// </summary>
public sealed class IngestionPipeline(
    AppDbContext db,
    BlobDocumentStore blobs,
    IDocumentTextExtractor extractor,
    MarkdownChunker chunker,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    SearchIndexWriter indexWriter,
    IPiiRedactor redactor,
    IOptions<IngestionOptions> options,
    ILogger<IngestionPipeline> logger)
{
    public async Task ProcessAsync(IngestionMessage message, CancellationToken cancellationToken)
    {
        var document = await db.Documents.SingleOrDefaultAsync(
            d => d.Id == message.DocumentId && d.TenantId == message.TenantId, cancellationToken);

        if (document is null)
        {
            // Deleted between upload and processing — nothing to do, complete the message.
            logger.LogInformation("Document {DocumentId} no longer exists; skipping", message.DocumentId);
            return;
        }

        if (document.Status == DocumentStatus.Indexed && document.ContentSha256 == message.ContentSha256)
        {
            logger.LogInformation("Document {DocumentId} already indexed; skipping duplicate delivery", document.Id);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        document.MarkProcessing();
        await db.SaveChangesAsync(cancellationToken);

        ExtractedDocument extracted;
        await using (var pdf = await blobs.OpenReadAsync(document.BlobName, cancellationToken))
        {
            extracted = await extractor.ExtractAsync(pdf, cancellationToken);
        }

        var markdown = extracted.Markdown;
        if (options.Value.RedactPii)
        {
            var redaction = redactor.Redact(markdown);
            markdown = redaction.Text;
            if (redaction.HasRedactions)
            {
                // Counts only — never log the values themselves.
                logger.LogInformation("Masked PII in {DocumentId}: {Counts}", document.Id, redaction.Counts);
            }
        }

        var chunks = chunker.Chunk(markdown);
        if (chunks.Count == 0)
        {
            throw new PermanentIngestionException("The document produced no text chunks.");
        }

        var vectors = await EmbedAsync(document, chunks, cancellationToken);

        var searchDocs = chunks.Select((chunk, i) => new ChunkDocument
        {
            Id = ChunkDocument.KeyFor(document.Id, chunk.Index),
            TenantId = document.TenantId,
            DocumentId = document.Id.ToString("N"),
            Title = document.Title,
            FileName = document.FileName,
            ChunkIndex = chunk.Index,
            PageStart = chunk.PageStart,
            PageEnd = chunk.PageEnd,
            SectionHeading = chunk.SectionHeading,
            Content = chunk.Content,
            ContentVector = vectors[i],
        }).ToList();

        await indexWriter.UpsertAsync(searchDocs, cancellationToken);
        var removed = await indexWriter.DeleteChunksAsync(document.TenantId, document.Id, chunks.Count, cancellationToken);

        document.MarkIndexed(extracted.PageCount, chunks.Count);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Indexed {DocumentId}: {Pages} pages, {Chunks} chunks ({Removed} stale removed) in {ElapsedMs} ms",
            document.Id, extracted.PageCount, chunks.Count, removed, stopwatch.ElapsedMilliseconds);
    }

    public async Task MarkFailedAsync(IngestionMessage message, string reason, CancellationToken cancellationToken)
    {
        var document = await db.Documents.SingleOrDefaultAsync(
            d => d.Id == message.DocumentId && d.TenantId == message.TenantId, cancellationToken);
        if (document is null)
        {
            return;
        }

        document.MarkFailed(reason);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The embedded text is "title + section + chunk" ("contextual chunk header"): a chunk that says
    /// "up to 5 days may be carried over" is much easier to match when the vector also knows it is from
    /// the Vacation Policy › Carry-over section. The stored/displayed content stays the raw chunk.
    /// </summary>
    private async Task<float[][]> EmbedAsync(PolicyDocument document, IReadOnlyList<TextChunk> chunks, CancellationToken cancellationToken)
    {
        var inputs = chunks
            .Select(c => $"Document: {document.Title}\nSection: {c.SectionHeading ?? "-"}\n\n{c.Content}")
            .ToList();

        var result = new float[inputs.Count][];
        var batchSize = Math.Max(1, options.Value.EmbeddingBatchSize);
        var generationOptions = new EmbeddingGenerationOptions { Dimensions = options.Value.EmbeddingDimensions };

        for (var offset = 0; offset < inputs.Count; offset += batchSize)
        {
            var batch = inputs.Skip(offset).Take(batchSize).ToList();
            var embeddings = await embedder.GenerateAsync(batch, generationOptions, cancellationToken);
            for (var i = 0; i < embeddings.Count; i++)
            {
                result[offset + i] = embeddings[i].Vector.ToArray();
            }
        }

        return result;
    }
}
