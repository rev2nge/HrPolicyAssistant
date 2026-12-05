using Microsoft.ML.Tokenizers;

namespace HrPolicyAssistant.Core.Chunking;

public interface ITokenCounter
{
    int Count(string text);
}

/// <summary>
/// Exact token counts for OpenAI embedding models (cl100k_base). Chunk sizes are defined in tokens,
/// not characters, because both the embedding input limit and LLM context are token-based —
/// and Cyrillic text is ~2–3x more tokens per character than English.
/// </summary>
public sealed class TiktokenTokenCounter : ITokenCounter
{
    private readonly Tokenizer _tokenizer;

    public TiktokenTokenCounter(string model = "text-embedding-3-small")
    {
        _tokenizer = TiktokenTokenizer.CreateForModel(model);
    }

    public int Count(string text) => string.IsNullOrEmpty(text) ? 0 : _tokenizer.CountTokens(text);
}

/// <summary>Deterministic, dependency-free counter used in unit tests (1 token = 1 whitespace-separated word).</summary>
public sealed class WordTokenCounter : ITokenCounter
{
    public int Count(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
