using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Privacy;
using HrPolicyAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using FeedbackEntity = HrPolicyAssistant.Core.Domain.Feedback;

namespace HrPolicyAssistant.Infrastructure.FeedbackLoop;

public sealed record FeedbackInput(
    Guid AnswerId,
    FeedbackRating Rating,
    string? Comment,
    string? CorrectedAnswer,
    IReadOnlyList<Guid> SuggestedDocumentIds);

public sealed record FeedbackResult(Guid FeedbackId, EvalCase? EvalCase);

/// <summary>
/// Saves 👍/👎 (+ optional correction) and turns it into an eval-set candidate:
///  * 👍 on a cited answer        → candidate "these cited documents are correct for this question"  (PendingReview)
///  * 👎 + suggested documents    → candidate with the user's documents as expected sources          (PendingReview)
///  * 👎 without documents        → candidate that a reviewer must label                              (NeedsLabel)
/// Nothing enters the eval set until an HR admin approves it.
/// </summary>
public sealed class FeedbackService(AppDbContext db, IPiiRedactor redactor)
{
    public async Task<FeedbackResult?> SubmitAsync(string tenantId, string userHash, FeedbackInput input, CancellationToken ct)
    {
        // Users can rate only their own answers. Not-found and not-yours look the same (no existence oracle).
        var answer = await db.Answers.SingleOrDefaultAsync(
            a => a.Id == input.AnswerId && a.TenantId == tenantId && a.UserHash == userHash, ct);
        if (answer is null)
        {
            return null;
        }

        // Suggested documents must belong to the same tenant.
        var requested = input.SuggestedDocumentIds.Distinct().Take(10).ToList();
        var suggested = requested.Count == 0
            ? []
            : await db.Documents
                .Where(d => d.TenantId == tenantId && requested.Contains(d.Id))
                .Select(d => d.Id)
                .ToListAsync(ct);

        var feedback = await db.Feedback.SingleOrDefaultAsync(f => f.AnswerId == answer.Id && f.UserHash == userHash, ct);
        if (feedback is null)
        {
            feedback = new FeedbackEntity { AnswerId = answer.Id, TenantId = tenantId, UserHash = userHash };
            db.Feedback.Add(feedback);
        }

        feedback.Rating = input.Rating;
        feedback.CommentRedacted = RedactOrNull(input.Comment);
        feedback.CorrectedAnswerRedacted = RedactOrNull(input.CorrectedAnswer);
        feedback.SuggestedDocumentIds = suggested;
        feedback.UpdatedAt = DateTimeOffset.UtcNow;

        var evalCase = await UpsertEvalCaseAsync(answer, feedback, ct);
        await db.SaveChangesAsync(ct);

        return new FeedbackResult(feedback.Id, evalCase);
    }

    private async Task<EvalCase?> UpsertEvalCaseAsync(AnswerRecord answer, FeedbackEntity feedback, CancellationToken ct)
    {
        var existing = await db.EvalCases.SingleOrDefaultAsync(c => c.FeedbackId == feedback.Id, ct);
        if (existing is { Status: EvalCaseStatus.Approved or EvalCaseStatus.Rejected })
        {
            return existing; // already reviewed: a changed vote does not silently rewrite the eval set
        }

        var (origin, expected, status) = feedback.Rating switch
        {
            FeedbackRating.Up when answer.CitedDocumentIds.Count > 0 =>
                (EvalCaseOrigin.FeedbackPositive, answer.CitedDocumentIds, EvalCaseStatus.PendingReview),
            FeedbackRating.Down when feedback.SuggestedDocumentIds.Count > 0 =>
                (EvalCaseOrigin.FeedbackCorrection, feedback.SuggestedDocumentIds, EvalCaseStatus.PendingReview),
            FeedbackRating.Down =>
                (EvalCaseOrigin.FeedbackCorrection, new List<Guid>(), EvalCaseStatus.NeedsLabel),
            _ => (EvalCaseOrigin.FeedbackPositive, (List<Guid>?)null, EvalCaseStatus.Rejected),
        };

        if (expected is null)
        {
            // 👍 on an answer without citations ("not found") carries no retrieval signal.
            if (existing is not null)
            {
                db.EvalCases.Remove(existing);
            }

            return null;
        }

        var sources = expected.Select(id => id.ToString()).ToList();

        if (existing is null)
        {
            existing = new EvalCase
            {
                TenantId = answer.TenantId,
                Question = answer.QuestionRedacted,
                FeedbackId = feedback.Id,
            };
            db.EvalCases.Add(existing);
        }

        existing.Origin = origin;
        existing.ExpectedSources = sources;
        existing.ReferenceAnswer = feedback.CorrectedAnswerRedacted;
        existing.Status = status;
        return existing;
    }

    private string? RedactOrNull(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : redactor.Redact(text.Trim()).Text;
}
