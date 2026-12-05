namespace HrPolicyAssistant.Core.Evaluation;

/// <summary>One retrieved item reduced to the identifiers an expected source can be matched against.</summary>
public sealed record RankedSource(string DocumentId, string FileName)
{
    public bool Matches(IEnumerable<string> expected) =>
        expected.Any(e =>
            string.Equals(e, DocumentId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, FileName, StringComparison.OrdinalIgnoreCase));
}

public static class RetrievalMetrics
{
    /// <summary>
    /// 1 if any of the first k retrieved chunks belongs to an expected document, else 0.
    /// Computed over chunks (not de-duplicated documents) because the top-k chunks are exactly
    /// what the LLM sees — this is the "right document in top-5" metric.
    /// </summary>
    public static bool HitAtK(IReadOnlyList<RankedSource> ranked, IReadOnlyCollection<string> expected, int k) =>
        expected.Count > 0 && ranked.Take(k).Any(r => r.Matches(expected));

    /// <summary>1/rank of the first relevant chunk within top k, or 0.</summary>
    public static double ReciprocalRank(IReadOnlyList<RankedSource> ranked, IReadOnlyCollection<string> expected, int k)
    {
        for (var i = 0; i < Math.Min(k, ranked.Count); i++)
        {
            if (ranked[i].Matches(expected))
            {
                return 1.0 / (i + 1);
            }
        }

        return 0;
    }

    /// <summary>Share of expected documents found in top k (useful for multi-document questions).</summary>
    public static double RecallAtK(IReadOnlyList<RankedSource> ranked, IReadOnlyCollection<string> expected, int k)
    {
        if (expected.Count == 0)
        {
            return 0;
        }

        var top = ranked.Take(k).ToList();
        var found = expected.Count(e => top.Any(r => r.Matches([e])));
        return (double)found / expected.Count;
    }
}
