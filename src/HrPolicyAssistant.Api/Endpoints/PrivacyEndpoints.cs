using HrPolicyAssistant.Api.Auth;
using HrPolicyAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrPolicyAssistant.Api.Endpoints;

public static class PrivacyEndpoints
{
    public static IEndpointRouteBuilder MapPrivacyEndpoints(this IEndpointRouteBuilder app)
    {
        // Right to erasure for the caller's own interaction history. Feedback rows cascade; eval cases created
        // from that feedback lose their link (FeedbackId → NULL) and keep only the already-redacted question.
        app.MapDelete("/api/me/data", async (ICurrentUser user, AppDbContext db, CancellationToken ct) =>
            {
                var tenantId = user.TenantId;
                var userHash = user.UserHash;
                var deleted = await db.Answers
                    .Where(a => a.TenantId == tenantId && a.UserHash == userHash)
                    .ExecuteDeleteAsync(ct);
                return Results.Ok(new { deletedAnswers = deleted });
            })
            .WithTags("Privacy")
            .RequireAuthorization(Policies.Employee);

        return app;
    }
}
