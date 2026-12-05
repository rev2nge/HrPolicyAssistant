using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Core.Rag;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using RagSearchMode = HrPolicyAssistant.Core.Rag.SearchMode;

namespace HrPolicyAssistant.Infrastructure.Search;

public sealed class AzureSearchRetriever(
    SearchClient search,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IOptions<AzureServicesOptions> azure,
    IOptions<IngestionOptions> ingestion) : IRetriever
{
    private static readonly string[] SelectFields =
        ["id", "documentId", "title", "fileName", "pageStart", "pageEnd", "sectionHeading", "content"];

    /// <summary>Candidates pulled from the vector index before fusion / re-ranking (semantic ranker looks at up to 50).</summary>
    private const int VectorCandidates = 50;

    public async Task<IReadOnlyList<RetrievedChunk>> SearchAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        // The tenant id comes from the validated token, never from the request body. It is validated again here
        // because it is interpolated into an OData filter (SearchFilter.Create also escapes quotes).
        if (!TenantIds.IsValid(request.TenantId))
        {
            throw new ArgumentException("Invalid tenant id.", nameof(request));
        }

        var options = new SearchOptions
        {
            Filter = SearchFilter.Create($"tenantId eq {request.TenantId}"),
            Size = request.Top,
        };

        foreach (var field in SelectFields)
        {
            options.Select.Add(field);
        }

        var useText = request.Mode is not RagSearchMode.Vector;
        var useVector = request.Mode is not RagSearchMode.Keyword;

        if (useVector)
        {
            var embeddings = await embedder.GenerateAsync(
                [request.Query],
                new EmbeddingGenerationOptions { Dimensions = ingestion.Value.EmbeddingDimensions },
                cancellationToken);

            options.VectorSearch = new VectorSearchOptions
            {
                // Pre-filter: apply the tenant filter *before* the k-NN search, otherwise another tenant's
                // near neighbours could consume the k slots and this tenant would get fewer (or zero) results.
                FilterMode = VectorFilterMode.PreFilter,
            };
            options.VectorSearch.Queries.Add(new VectorizedQuery(embeddings[0].Vector)
            {
                KNearestNeighborsCount = VectorCandidates,
                Fields = { "contentVector" },
            });
        }

        if (request.Mode == RagSearchMode.HybridSemantic)
        {
            options.QueryType = SearchQueryType.Semantic;
            options.SemanticSearch = new SemanticSearchOptions
            {
                SemanticConfigurationName = azure.Value.Search.SemanticConfiguration,
            };
        }

        var response = await search.SearchAsync<ChunkDocument>(useText ? request.Query : null, options, cancellationToken);

        var results = new List<RetrievedChunk>(request.Top);
        await foreach (var result in response.Value.GetResultsAsync().WithCancellation(cancellationToken))
        {
            var doc = result.Document;
            results.Add(new RetrievedChunk(
                ChunkId: doc.Id,
                DocumentId: Guid.ParseExact(doc.DocumentId, "N"),
                Title: doc.Title,
                FileName: doc.FileName,
                PageStart: doc.PageStart,
                PageEnd: doc.PageEnd,
                Section: doc.SectionHeading,
                Content: doc.Content,
                Score: result.Score ?? 0,
                RerankerScore: result.SemanticSearch?.RerankerScore));
        }

        return results;
    }
}
