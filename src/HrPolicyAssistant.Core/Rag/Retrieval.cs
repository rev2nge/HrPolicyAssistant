namespace HrPolicyAssistant.Core.Rag;

public enum SearchMode
{
    /// <summary>BM25 full-text only.</summary>
    Keyword,

    /// <summary>Embedding similarity (HNSW) only.</summary>
    Vector,

    /// <summary>BM25 + vector fused with Reciprocal Rank Fusion.</summary>
    Hybrid,

    /// <summary>Hybrid, then re-ranked by the Azure AI Search semantic ranker (cross-encoder).</summary>
    HybridSemantic,
}

public sealed record RetrievalRequest(string TenantId, string Query, int Top, SearchMode Mode);

public sealed record RetrievedChunk(
    string ChunkId,
    Guid DocumentId,
    string Title,
    string FileName,
    int PageStart,
    int PageEnd,
    string? Section,
    string Content,
    double Score,
    double? RerankerScore);

public interface IRetriever
{
    Task<IReadOnlyList<RetrievedChunk>> SearchAsync(RetrievalRequest request, CancellationToken cancellationToken);
}
