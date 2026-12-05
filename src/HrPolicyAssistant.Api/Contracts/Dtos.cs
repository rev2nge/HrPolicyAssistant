using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Rag;

namespace HrPolicyAssistant.Api.Contracts;

public sealed record AskRequest(string Question);

/// <summary>Mode null = the server default (Rag:Mode), so clients don't need to know which modes the Search tier supports.</summary>
public sealed record SearchRequest(string Query, int Top = 5, SearchMode? Mode = null);

public sealed record SearchHit(
    string ChunkId,
    Guid DocumentId,
    string Title,
    string FileName,
    int PageStart,
    int PageEnd,
    string? Section,
    double Score,
    double? RerankerScore,
    string Snippet);

public sealed record FeedbackRequest(
    Guid AnswerId,
    string Rating,
    string? Comment,
    string? CorrectedAnswer,
    IReadOnlyList<Guid>? SuggestedDocumentIds);

public sealed record FeedbackResponse(Guid FeedbackId, Guid? EvalCaseId, string? EvalCaseStatus);

public sealed record DocumentDto(
    Guid Id,
    string Title,
    string FileName,
    DocumentStatus Status,
    long SizeBytes,
    int? PageCount,
    int? ChunkCount,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ProcessedAt)
{
    public static DocumentDto From(PolicyDocument d) =>
        new(d.Id, d.Title, d.FileName, d.Status, d.SizeBytes, d.PageCount, d.ChunkCount, d.Error, d.CreatedAt, d.ProcessedAt);
}

public sealed record DocumentOption(Guid Id, string Title);

public sealed record EvalCaseDto(
    Guid Id,
    string Question,
    IReadOnlyList<string> ExpectedSources,
    string? ReferenceAnswer,
    EvalCaseOrigin Origin,
    EvalCaseStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt)
{
    public static EvalCaseDto From(EvalCase c) =>
        new(c.Id, c.Question, c.ExpectedSources, c.ReferenceAnswer, c.Origin, c.Status, c.CreatedAt, c.ReviewedAt);
}

public sealed record ReviewEvalCaseRequest(EvalCaseStatus Status, IReadOnlyList<string>? ExpectedSources, string? Question);

public sealed record MeResponse(string TenantId, bool IsHrAdmin);
