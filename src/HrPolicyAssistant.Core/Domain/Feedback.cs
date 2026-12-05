namespace HrPolicyAssistant.Core.Domain;

public enum FeedbackRating
{
    Down = -1,
    Up = 1,
}

public sealed class Feedback
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid AnswerId { get; init; }
    public required string TenantId { get; init; }
    public required string UserHash { get; init; }
    public FeedbackRating Rating { get; set; }
    public string? CommentRedacted { get; set; }
    public string? CorrectedAnswerRedacted { get; set; }

    /// <summary>Documents the user says should have been used (👎 + correction).</summary>
    public List<Guid> SuggestedDocumentIds { get; set; } = [];

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
