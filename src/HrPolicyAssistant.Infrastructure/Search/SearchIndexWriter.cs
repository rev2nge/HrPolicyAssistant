using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using HrPolicyAssistant.Core.Ingestion;

namespace HrPolicyAssistant.Infrastructure.Search;

public sealed class SearchIndexWriter(SearchClient search)
{
    // ~1536 floats per vector ≈ 15 KB of JSON; 100 docs per request stays far below the 16 MB payload limit.
    private const int BatchSize = 100;

    public async Task UpsertAsync(IReadOnlyList<ChunkDocument> chunks, CancellationToken cancellationToken)
    {
        foreach (var batch in chunks.Chunk(BatchSize))
        {
            await search.IndexDocumentsAsync(
                IndexDocumentsBatch.MergeOrUpload(batch),
                new IndexDocumentsOptions { ThrowOnAnyError = true },
                cancellationToken);
        }
    }

    /// <summary>
    /// Deletes chunks of a document with chunkIndex &gt;= <paramref name="fromChunkIndex"/>.
    /// After re-ingestion this removes the tail left over from a longer previous version; with 0 it removes the whole document.
    /// </summary>
    public async Task<int> DeleteChunksAsync(string tenantId, Guid documentId, int fromChunkIndex, CancellationToken cancellationToken)
    {
        if (!TenantIds.IsValid(tenantId))
        {
            throw new ArgumentException("Invalid tenant id.", nameof(tenantId));
        }

        var options = new SearchOptions
        {
            Filter = SearchFilter.Create(
                $"tenantId eq {tenantId} and documentId eq {documentId.ToString("N")} and chunkIndex ge {fromChunkIndex}"),
            Size = 1000,
        };
        options.Select.Add("id");

        // Collect first, delete afterwards: the index is near-real-time, so paging while deleting is unreliable.
        var keys = new List<string>();
        var skip = 0;
        while (true)
        {
            options.Skip = skip;
            var response = await search.SearchAsync<ChunkDocument>("*", options, cancellationToken);
            var page = new List<string>();
            await foreach (var result in response.Value.GetResultsAsync().WithCancellation(cancellationToken))
            {
                page.Add(result.Document.Id);
            }

            keys.AddRange(page);
            if (page.Count < options.Size)
            {
                break;
            }

            skip += page.Count;
        }

        foreach (var batch in keys.Chunk(1000))
        {
            await search.DeleteDocumentsAsync("id", batch, new IndexDocumentsOptions { ThrowOnAnyError = true }, cancellationToken);
        }

        return keys.Count;
    }
}
