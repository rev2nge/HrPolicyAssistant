namespace HrPolicyAssistant.Core.Domain;

public enum EvalCaseOrigin
{
    Seed = 0,
    FeedbackPositive = 1,
    FeedbackCorrection = 2,
}

public enum EvalCaseStatus
{
    /// <summary>👎 without a suggested source — a reviewer must pick the expected documents.</summary>
    NeedsLabel = 0,
    PendingReview = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>
/// A question with the documents that should be retrieved for it.
/// Feedback creates candidates; only reviewer-approved cases are exported into the eval set,
/// so one angry 👎 cannot silently change the quality bar.
/// </summary>
public sealed class EvalCase
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string TenantId { get; init; }
    public required string Question { get; set; }

    /// <summary>Document ids or file names; the eval runner accepts both.</summary>
    public List<string> ExpectedSources { get; set; } = [];

    public string? ReferenceAnswer { get; set; }
    public EvalCaseOrigin Origin { get; set; }
    public EvalCaseStatus Status { get; set; }
    public Guid? FeedbackId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReviewedAt { get; set; }
}
