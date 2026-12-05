namespace HrPolicyAssistant.Core.Domain;

/// <summary>
/// One question/answer exchange. Stored so feedback can be linked to what the model actually saw.
/// Question and answer are PII-redacted before persisting; rows are purged after a retention period.
/// </summary>
public sealed class AnswerRecord
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string TenantId { get; init; }
    public required string UserHash { get; init; }
    public required string QuestionRedacted { get; init; }
    public required string AnswerRedacted { get; init; }

    /// <summary>Document ids of the chunks passed to the model, in rank order (may contain duplicates).</summary>
    public List<Guid> RetrievedDocumentIds { get; init; } = [];

    /// <summary>Document ids the model actually cited.</summary>
    public List<Guid> CitedDocumentIds { get; init; } = [];

    public bool Grounded { get; init; }
    public required string Model { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int LatencyMs { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
