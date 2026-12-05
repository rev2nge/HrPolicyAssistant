using System.Text.Json.Serialization;

namespace HrPolicyAssistant.Infrastructure.Search;

/// <summary>One chunk in the Azure AI Search index.</summary>
public sealed class ChunkDocument
{
    /// <summary>Deterministic key "{documentId:N}_{chunkIndex:D4}" → re-ingesting the same document overwrites, never duplicates.</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;

    /// <summary>Security filter. Every query is constrained with tenantId eq '...'.</summary>
    [JsonPropertyName("tenantId")] public string TenantId { get; set; } = string.Empty;

    [JsonPropertyName("documentId")] public string DocumentId { get; set; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("fileName")] public string FileName { get; set; } = string.Empty;
    [JsonPropertyName("chunkIndex")] public int ChunkIndex { get; set; }
    [JsonPropertyName("pageStart")] public int PageStart { get; set; }
    [JsonPropertyName("pageEnd")] public int PageEnd { get; set; }
    [JsonPropertyName("sectionHeading")] public string? SectionHeading { get; set; }
    [JsonPropertyName("content")] public string Content { get; set; } = string.Empty;

    [JsonPropertyName("contentVector")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? ContentVector { get; set; }

    public static string KeyFor(Guid documentId, int chunkIndex) => $"{documentId:N}_{chunkIndex:D4}";
}
