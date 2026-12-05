using HrPolicyAssistant.Api.Auth;
using HrPolicyAssistant.Api.Contracts;
using HrPolicyAssistant.Api.RateLimiting;
using HrPolicyAssistant.Core.Rag;
using HrPolicyAssistant.Infrastructure.Rag;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.Endpoints;

public static class ChatEndpoints
{
    private const int MaxQuestionLength = 1000;

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/chat/ask", AskAsync)
            .WithTags("Chat")
            .RequireAuthorization(Policies.Employee)
            .RequireRateLimiting(RateLimitPolicies.Ask)
            .Produces<RagAnswer>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Retrieval only, no LLM call: used by the eval runner, the MCP search_policies tool and for debugging
        // relevance. Same tenant filter as /ask, so it returns nothing a user couldn't already see as a citation.
        app.MapPost("/api/search", SearchAsync)
            .WithTags("Search")
            .RequireAuthorization(Policies.Employee)
            .RequireRateLimiting(RateLimitPolicies.Search)
            .Produces<IReadOnlyList<SearchHit>>();

        return app;
    }

    private static async Task<IResult> AskAsync(AskRequest request, ICurrentUser user, RagAnswerService rag, CancellationToken ct)
    {
        var question = request.Question?.Trim() ?? string.Empty;
        if (question.Length is 0 or > MaxQuestionLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["question"] = [$"Question must be 1–{MaxQuestionLength} characters."],
            });
        }

        var answer = await rag.AskAsync(user.TenantId, user.UserHash, question, ct);
        return Results.Ok(answer);
    }

    private static async Task<IResult> SearchAsync(
        SearchRequest request, ICurrentUser user, IRetriever retriever, IOptions<RagOptions> ragOptions, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length > MaxQuestionLength || request.Top is < 1 or > 50)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["query"] = ["Query must be 1–1000 characters and top must be 1–50."],
            });
        }

        var chunks = await retriever.SearchAsync(new RetrievalRequest(user.TenantId, request.Query.Trim(), request.Top, request.Mode ?? ragOptions.Value.Mode), ct);
        var hits = chunks.Select(c => new SearchHit(
            c.ChunkId, c.DocumentId, c.Title, c.FileName, c.PageStart, c.PageEnd, c.Section, c.Score, c.RerankerScore,
            c.Content.Length <= 200 ? c.Content : c.Content[..200] + "…"));
        return Results.Ok(hits);
    }
}
