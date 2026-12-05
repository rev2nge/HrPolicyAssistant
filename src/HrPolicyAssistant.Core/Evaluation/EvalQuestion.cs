using System.Text.Json.Serialization;

namespace HrPolicyAssistant.Core.Evaluation;

/// <summary>One line of eval/dataset/questions.jsonl (and of the approved-feedback export).</summary>
public sealed record EvalQuestion(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("question")] string Question,
    [property: JsonPropertyName("expectedSources")] IReadOnlyList<string> ExpectedSources,
    [property: JsonPropertyName("lang")] string? Lang = null,
    [property: JsonPropertyName("tags")] IReadOnlyList<string>? Tags = null,
    [property: JsonPropertyName("origin")] string? Origin = "seed");
