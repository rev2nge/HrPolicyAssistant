using System.Text.RegularExpressions;

namespace HrPolicyAssistant.Core.Privacy;

public sealed record RedactionResult(string Text, IReadOnlyDictionary<string, int> Counts)
{
    public bool HasRedactions => Counts.Count > 0;
}

public interface IPiiRedactor
{
    RedactionResult Redact(string text);
}

public sealed class PiiRedactionOptions
{
    /// <summary>Exact values that must survive redaction, e.g. the shared HR mailbox quoted in policies.</summary>
    public List<string> Allowlist { get; set; } = [];

    /// <summary>13-digit national ids (e.g. Moldovan IDNP). Disable if your corpus has 13-digit reference numbers.</summary>
    public bool RedactNationalIds { get; set; } = true;
}

/// <summary>
/// Deterministic, fast, offline PII masking for the data *we* store or send onward:
/// user questions, answers, feedback comments/corrections, and (optionally) document text before indexing.
///
/// It is intentionally conservative and pattern-based (emails, phones, IBANs, payment cards, national ids).
/// It does not detect names — see README for the Azure AI Language PII option if that matters for your data.
/// </summary>
public sealed partial class RegexPiiRedactor(PiiRedactionOptions options) : IPiiRedactor
{
    private readonly HashSet<string> _allowlist = new(options.Allowlist, StringComparer.OrdinalIgnoreCase);
    private readonly bool _redactNationalIds = options.RedactNationalIds;

    public RegexPiiRedactor() : this(new PiiRedactionOptions())
    {
    }

    public RedactionResult Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new RedactionResult(text ?? string.Empty, new Dictionary<string, int>());
        }

        var counts = new Dictionary<string, int>();

        // Order matters: the more specific patterns run first so a card number is not reported as a phone.
        text = Email().Replace(text, m => Replace(m, "EMAIL", counts));
        text = Iban().Replace(text, m => Replace(m, "IBAN", counts));
        text = DigitRun().Replace(text, m => ClassifyDigitRun(m, counts));
        text = Phone().Replace(text, m => IsPhone(m.Value) ? Replace(m, "PHONE", counts) : m.Value);

        return new RedactionResult(text, counts);
    }

    private string Replace(Match match, string label, Dictionary<string, int> counts)
    {
        if (_allowlist.Contains(match.Value))
        {
            return match.Value;
        }

        counts[label] = counts.GetValueOrDefault(label) + 1;
        return $"[{label}]";
    }

    private string ClassifyDigitRun(Match match, Dictionary<string, int> counts)
    {
        var digits = new string(match.Value.Where(char.IsAsciiDigit).ToArray());

        if (digits.Length is >= 13 and <= 19 && PassesLuhn(digits))
        {
            return Replace(match, "CARD", counts);
        }

        if (_redactNationalIds && digits.Length == 13 && match.Value.All(char.IsAsciiDigit))
        {
            return Replace(match, "NATIONAL_ID", counts);
        }

        return match.Value;
    }

    private static bool IsPhone(string candidate)
    {
        var digitCount = candidate.Count(char.IsAsciiDigit);
        if (digitCount is < 9 or > 15)
        {
            return false;
        }

        // ISO dates and date ranges look like phone numbers to a naive regex.
        return !IsoDate().IsMatch(candidate);
    }

    internal static bool PassesLuhn(string digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return sum % 10 == 0;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?:\s?[A-Z0-9]{4}){2,7}(?:\s?[A-Z0-9]{1,4})?\b")]
    private static partial Regex Iban();

    // 13–19 digits, optionally grouped by single spaces or dashes (card-style "4111 1111 1111 1111").
    [GeneratedRegex(@"(?<![\w-])\d(?:[ -]?\d){12,18}(?![\w-])")]
    private static partial Regex DigitRun();

    [GeneratedRegex(@"(?<![\w+])(?:\+\d{1,3}[\s.\-]?)?(?:\(\d{1,4}\)[\s.\-]?)?\d{2,4}(?:[\s.\-]?\d{2,4}){2,4}(?!\w)")]
    private static partial Regex Phone();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex IsoDate();
}
