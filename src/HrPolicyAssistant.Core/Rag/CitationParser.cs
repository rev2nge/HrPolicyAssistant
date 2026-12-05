using System.Text.RegularExpressions;

namespace HrPolicyAssistant.Core.Rag;

public static partial class CitationParser
{
    /// <summary>
    /// Returns distinct source numbers cited in the answer, in order of first appearance.
    /// Accepts "[1]", "[1][2]" and "[1, 2]". Numbers outside 1..sourceCount are dropped
    /// (a hallucinated citation must not turn into a link to a random document).
    /// </summary>
    public static IReadOnlyList<int> Parse(string answer, int sourceCount)
    {
        if (string.IsNullOrEmpty(answer) || sourceCount <= 0)
        {
            return [];
        }

        var result = new List<int>();
        foreach (Match match in Marker().Matches(answer))
        {
            foreach (var part in match.Groups[1].Value.Split(','))
            {
                if (int.TryParse(part.Trim(), out var n) && n >= 1 && n <= sourceCount && !result.Contains(n))
                {
                    result.Add(n);
                }
            }
        }

        return result;
    }

    /// <summary>Removes citation markers that point at non-existent sources, so the UI never renders a dead link.</summary>
    public static string StripInvalid(string answer, int sourceCount) =>
        Marker().Replace(answer, m =>
        {
            var valid = m.Groups[1].Value
                .Split(',')
                .Select(p => int.TryParse(p.Trim(), out var n) ? n : 0)
                .Where(n => n >= 1 && n <= sourceCount)
                .ToList();
            return valid.Count == 0 ? string.Empty : string.Concat(valid.Select(n => $"[{n}]"));
        });

    [GeneratedRegex(@"\[(\d{1,2}(?:\s*,\s*\d{1,2})*)\]")]
    private static partial Regex Marker();
}
