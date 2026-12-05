namespace HrPolicyAssistant.Core.Domain;

public enum DocumentStatus
{
    Uploaded = 0,
    Processing = 1,
    Indexed = 2,
    Failed = 3,
}

/// <summary>An uploaded HR policy PDF. The binary lives in Blob Storage, chunks live in Azure AI Search.</summary>
public sealed class PolicyDocument
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string TenantId { get; init; }
    public required string Title { get; set; }

    /// <summary>Original file name, shown in citations. Never used as a storage path.</summary>
    public required string FileName { get; init; }

    /// <summary>Opaque blob path: {tenantId}/{documentId}.pdf</summary>
    public required string BlobName { get; init; }

    public long SizeBytes { get; init; }
    public required string ContentSha256 { get; init; }

    /// <summary>Pseudonymised id of the uploader (HMAC), not the raw user id.</summary>
    public required string UploadedByHash { get; init; }

    public DocumentStatus Status { get; private set; } = DocumentStatus.Uploaded;
    public int? PageCount { get; private set; }
    public int? ChunkCount { get; private set; }
    public string? Error { get; private set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; private set; }

    public void MarkProcessing()
    {
        Status = DocumentStatus.Processing;
        Error = null;
    }

    public void MarkIndexed(int pageCount, int chunkCount)
    {
        Status = DocumentStatus.Indexed;
        PageCount = pageCount;
        ChunkCount = chunkCount;
        Error = null;
        ProcessedAt = DateTimeOffset.UtcNow;
    }

    public void MarkFailed(string error)
    {
        Status = DocumentStatus.Failed;
        Error = error.Length > 1000 ? error[..1000] : error;
        ProcessedAt = DateTimeOffset.UtcNow;
    }

    public void ResetForReindex() => Status = DocumentStatus.Uploaded;
}
