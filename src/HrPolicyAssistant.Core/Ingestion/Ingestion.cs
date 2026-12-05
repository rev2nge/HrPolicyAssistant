using System.Text.RegularExpressions;

namespace HrPolicyAssistant.Core.Ingestion;

/// <summary>Service Bus message body. Carries ids only — never document content or user data.</summary>
public sealed record IngestionMessage(Guid DocumentId, string TenantId, string ContentSha256);

public sealed record ExtractedDocument(string Markdown, int PageCount);

public interface IDocumentTextExtractor
{
    Task<ExtractedDocument> ExtractAsync(Stream pdf, CancellationToken cancellationToken);
}

/// <summary>Thrown for inputs that will never succeed on retry (corrupt/encrypted PDF, empty text). The message is dead-lettered at once.</summary>
public sealed class PermanentIngestionException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class IngestionOptions
{
    public const string Section = "Ingestion";

    public string QueueName { get; set; } = "ingest-documents";
    public string BlobContainer { get; set; } = "policies";
    public int EmbeddingBatchSize { get; set; } = 16;
    public int EmbeddingDimensions { get; set; } = 1536;

    /// <summary>Mask emails/phones/ids in policy text before it is embedded and indexed.</summary>
    public bool RedactPii { get; set; } = true;

    /// <summary>Must match the queue's MaxDeliveryCount; on the last attempt the document is marked Failed.</summary>
    public int MaxDeliveryCount { get; set; } = 5;

    public long MaxUploadBytes { get; set; } = 20 * 1024 * 1024;
}

public static partial class TenantIds
{
    /// <summary>Tenant ids go into blob paths and OData filters, so the alphabet is restricted up front.</summary>
    public static bool IsValid(string? tenantId) => tenantId is not null && Pattern().IsMatch(tenantId);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Pattern();
}
