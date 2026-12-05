namespace HrPolicyAssistant.Core.Rag;

public sealed class RagOptions
{
    public const string Section = "Rag";

    public int TopK { get; set; } = 5;

    public SearchMode Mode { get; set; } = SearchMode.HybridSemantic;

    /// <summary>
    /// Semantic ranker score is 0..4. Below this, a chunk is considered irrelevant; if nothing passes,
    /// we answer "not found" without calling the LLM (cheaper and no hallucination).
    /// Ignored for modes without the semantic ranker (RRF scores are not comparable across queries).
    /// </summary>
    public double MinRerankerScore { get; set; } = 1.2;

    public int MaxContextTokens { get; set; } = 3000;

    public int MaxOutputTokens { get; set; } = 1200;

    /// <summary>Null = don't send (reasoning models such as gpt-5.x reject custom temperature).</summary>
    public float? Temperature { get; set; }

    public string NotFoundAnswer { get; set; } =
        "I couldn't find this in the HR policies that are available to me. Please contact HR directly.";
}
