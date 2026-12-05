using System.Diagnostics;
using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Privacy;
using HrPolicyAssistant.Core.Rag;
using HrPolicyAssistant.Infrastructure.Persistence;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Infrastructure.Rag;

public sealed record RagCitation(
    int Number,
    Guid DocumentId,
    string Title,
    string FileName,
    int PageStart,
    int PageEnd,
    string? Section,
    string Snippet);

public sealed record RagAnswer(
    Guid AnswerId,
    string Answer,
    IReadOnlyList<RagCitation> Citations,
    bool Found,
    bool Grounded,
    int InputTokens,
    int OutputTokens,
    int LatencyMs);

public sealed class RagAnswerService(
    IRetriever retriever,
    IChatClient chat,
    PromptBuilder promptBuilder,
    IPiiRedactor redactor,
    AppDbContext db,
    IOptions<RagOptions> ragOptions,
    IOptions<AzureServicesOptions> azure,
    ILogger<RagAnswerService> logger)
{
    private const int SnippetLength = 280;

    public async Task<RagAnswer> AskAsync(string tenantId, string userHash, string question, CancellationToken cancellationToken)
    {
        var options = ragOptions.Value;
        var stopwatch = Stopwatch.StartNew();

        // Data minimisation: personal data typed into a question is not needed to find a policy,
        // so it is masked before it reaches the embedding model, the search service, the LLM or the database.
        var safeQuestion = redactor.Redact(question).Text;

        var retrieved = await retriever.SearchAsync(
            new RetrievalRequest(tenantId, safeQuestion, options.TopK, options.Mode), cancellationToken);

        var relevant = options.Mode == SearchMode.HybridSemantic
            ? retrieved.Where(c => (c.RerankerScore ?? 0) >= options.MinRerankerScore).ToList()
            : retrieved.ToList();

        if (relevant.Count == 0)
        {
            logger.LogInformation("No relevant chunks for tenant {TenantId} (retrieved {Count})", tenantId, retrieved.Count);
            return await SaveAsync(tenantId, userHash, safeQuestion, options.NotFoundAnswer, retrieved, [],
                found: false, inputTokens: 0, outputTokens: 0, stopwatch, cancellationToken);
        }

        var prompt = promptBuilder.Build(safeQuestion, relevant);
        var response = await chat.GetResponseAsync(
            [new ChatMessage(ChatRole.System, prompt.System), new ChatMessage(ChatRole.User, prompt.User)],
            new ChatOptions { MaxOutputTokens = options.MaxOutputTokens, Temperature = options.Temperature },
            cancellationToken);

        var answer = CitationParser.StripInvalid(response.Text ?? string.Empty, prompt.Sources.Count).Trim();
        if (answer.Length == 0)
        {
            answer = options.NotFoundAnswer;
        }

        var citations = CitationParser.Parse(answer, prompt.Sources.Count)
            .Select(n => prompt.Sources[n - 1])
            .Select(s => new RagCitation(
                s.Number,
                s.Chunk.DocumentId,
                s.Chunk.Title,
                s.Chunk.FileName,
                s.Chunk.PageStart,
                s.Chunk.PageEnd,
                s.Chunk.Section,
                Snippet(s.Chunk.Content)))
            .ToList();

        return await SaveAsync(tenantId, userHash, safeQuestion, answer, relevant, citations,
            found: true,
            inputTokens: (int)(response.Usage?.InputTokenCount ?? 0),
            outputTokens: (int)(response.Usage?.OutputTokenCount ?? 0),
            stopwatch, cancellationToken);
    }

    private async Task<RagAnswer> SaveAsync(
        string tenantId,
        string userHash,
        string safeQuestion,
        string answer,
        IReadOnlyList<RetrievedChunk> retrieved,
        IReadOnlyList<RagCitation> citations,
        bool found,
        int inputTokens,
        int outputTokens,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var latency = (int)stopwatch.ElapsedMilliseconds;
        var grounded = citations.Count > 0;

        var record = new AnswerRecord
        {
            TenantId = tenantId,
            UserHash = userHash,
            QuestionRedacted = Truncate(safeQuestion, 2000),
            AnswerRedacted = Truncate(redactor.Redact(answer).Text, 8000),
            RetrievedDocumentIds = retrieved.Select(c => c.DocumentId).ToList(),
            CitedDocumentIds = citations.Select(c => c.DocumentId).Distinct().ToList(),
            Grounded = grounded,
            Model = azure.Value.OpenAI.ChatDeployment,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            LatencyMs = latency,
        };

        db.Answers.Add(record);
        await db.SaveChangesAsync(cancellationToken);

        // Metrics, not content: these are safe to ship to Application Insights.
        logger.LogInformation(
            "Answered {AnswerId}: found={Found} grounded={Grounded} citations={Citations} tokens={InputTokens}/{OutputTokens} latency={LatencyMs}ms",
            record.Id, found, grounded, citations.Count, inputTokens, outputTokens, latency);

        return new RagAnswer(record.Id, answer, citations, found, grounded, inputTokens, outputTokens, latency);
    }

    private static string Snippet(string content)
    {
        var flat = content.ReplaceLineEndings(" ").Trim();
        return flat.Length <= SnippetLength ? flat : flat[..SnippetLength].TrimEnd() + "…";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
