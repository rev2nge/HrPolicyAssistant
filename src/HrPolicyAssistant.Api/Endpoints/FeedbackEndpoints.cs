using System.Text;
using System.Text.Json;
using HrPolicyAssistant.Api.Auth;
using HrPolicyAssistant.Api.Contracts;
using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Evaluation;
using HrPolicyAssistant.Infrastructure.FeedbackLoop;
using HrPolicyAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrPolicyAssistant.Api.Endpoints;

public static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/feedback", SubmitAsync)
            .WithTags("Feedback")
            .RequireAuthorization(Policies.Employee)
            .Produces<FeedbackResponse>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status404NotFound);

        var eval = app.MapGroup("/api/eval")
            .WithTags("Evaluation")
            .RequireAuthorization(Policies.HrAdmin);

        eval.MapGet("/cases", ListCasesAsync);
        eval.MapPut("/cases/{id:guid}", ReviewCaseAsync);
        eval.MapGet("/cases/export", ExportAsync);

        return app;
    }

    private static async Task<IResult> SubmitAsync(FeedbackRequest request, ICurrentUser user, FeedbackService feedback, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        FeedbackRating? rating = request.Rating?.ToLowerInvariant() switch
        {
            "up" => FeedbackRating.Up,
            "down" => FeedbackRating.Down,
            _ => null,
        };

        if (rating is null)
        {
            errors["rating"] = ["Rating must be 'up' or 'down'."];
        }

        if (request.Comment?.Length > 2000)
        {
            errors["comment"] = ["Max 2000 characters."];
        }

        if (request.CorrectedAnswer?.Length > 4000)
        {
            errors["correctedAnswer"] = ["Max 4000 characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await feedback.SubmitAsync(
            user.TenantId,
            user.UserHash,
            new FeedbackInput(request.AnswerId, rating!.Value, request.Comment, request.CorrectedAnswer, request.SuggestedDocumentIds ?? []),
            ct);

        return result is null
            ? Results.NotFound()
            : Results.Ok(new FeedbackResponse(result.FeedbackId, result.EvalCase?.Id, result.EvalCase?.Status.ToString()));
    }

    private static async Task<IResult> ListCasesAsync(string? status, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var query = db.EvalCases.AsNoTracking().Where(c => c.TenantId == tenantId);
        if (!string.IsNullOrEmpty(status))
        {
            // Case-insensitive so both "pendingReview" (JSON casing) and "PendingReview" work.
            if (!Enum.TryParse<EvalCaseStatus>(status, ignoreCase: true, out var parsed))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Unknown status."] });
            }

            query = query.Where(c => c.Status == parsed);
        }

        var cases = await query.OrderByDescending(c => c.CreatedAt).Take(500).ToListAsync(ct);
        return Results.Ok(cases.Select(EvalCaseDto.From));
    }

    private static async Task<IResult> ReviewCaseAsync(Guid id, ReviewEvalCaseRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var evalCase = await db.EvalCases.SingleOrDefaultAsync(c => c.Id == id && c.TenantId == tenantId, ct);
        if (evalCase is null)
        {
            return Results.NotFound();
        }

        if (request.Question?.Length > 1000 || request.ExpectedSources?.Count > 20 || request.ExpectedSources?.Any(s => s?.Length > 200) == true)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = ["Question max 1000 characters; at most 20 expected sources of max 200 characters."],
            });
        }

        if (request.ExpectedSources is not null)
        {
            evalCase.ExpectedSources = request.ExpectedSources.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();
        }

        if (!string.IsNullOrWhiteSpace(request.Question))
        {
            evalCase.Question = request.Question.Trim();
        }

        if (request.Status == EvalCaseStatus.Approved && evalCase.ExpectedSources.Count == 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["expectedSources"] = ["An approved case needs at least one expected source."],
            });
        }

        evalCase.Status = request.Status;
        evalCase.ReviewedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.Ok(EvalCaseDto.From(evalCase));
    }

    /// <summary>Approved cases in the same JSONL format as eval/dataset/questions.jsonl, so the runner can merge them.</summary>
    private static async Task<IResult> ExportAsync(ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var approved = await db.EvalCases.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.Status == EvalCaseStatus.Approved)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        foreach (var c in approved)
        {
            var line = new EvalQuestion(
                // Full id: the first hex digits of a version 7 Guid are a timestamp, so a prefix would collide.
                Id: $"fb-{c.Id:N}",
                Question: c.Question,
                ExpectedSources: c.ExpectedSources,
                Origin: c.Origin.ToString());
            sb.AppendLine(JsonSerializer.Serialize(line));
        }

        return Results.Text(sb.ToString(), "application/x-ndjson", Encoding.UTF8);
    }
}
