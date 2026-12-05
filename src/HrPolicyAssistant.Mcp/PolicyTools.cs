using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace HrPolicyAssistant.Mcp;

/// <summary>
/// MCP tools exposed to agents (Claude Desktop, Claude Code, VS Code, custom agents).
/// Two levels: search_policies returns raw passages so the agent can reason over them itself;
/// ask_policy runs the full server-side RAG pipeline and returns a grounded answer with citations.
/// </summary>
[McpServerToolType]
public sealed class PolicyTools(HrPolicyApiClient api, IOptions<HrApiOptions> options)
{
    [McpServerTool(Name = "search_policies", ReadOnly = true)]
    [Description(
        "Searches the company's HR policy documents (leave, remote work, expenses, benefits, conduct, etc.) " +
        "and returns the most relevant passages with document title, section and pages. " +
        "Use it to find exact policy wording; cite the document and section when you answer.")]
    public async Task<string> SearchPolicies(
        [Description("What to look for, in natural language, e.g. 'how many vacation days do new employees get'.")]
        string query,
        [Description("Tenant (company) id. Omit to use the default tenant.")]
        string? tenant = null,
        [Description("Number of passages to return, 1-10. Default 5.")]
        int top = 5,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveTenant(tenant, out var resolved, out var error))
        {
            return error;
        }

        try
        {
            var hits = await api.SearchAsync(resolved, query, Math.Clamp(top, 1, 10), cancellationToken);
            if (hits.Count == 0)
            {
                return $"No HR policy passages found for \"{query}\" (tenant '{resolved}').";
            }

            var sb = new StringBuilder($"Top {hits.Count} passages for \"{query}\" (tenant '{resolved}'):\n");
            for (var i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                sb.Append('\n').Append(i + 1).Append(". ").Append(h.Title)
                  .Append(h.Section is null ? "" : $" — {h.Section}")
                  .Append($" ({h.FileName}, {Pages(h.PageStart, h.PageEnd)}; documentId {h.DocumentId})\n")
                  .Append("   ").Append(h.Snippet.ReplaceLineEndings(" ")).Append('\n');
            }

            return sb.ToString();
        }
        catch (HrApiException e)
        {
            return Explain(e);
        }
    }

    [McpServerTool(Name = "ask_policy", ReadOnly = true)]
    [Description(
        "Answers a question about the company's HR policies using the HR Policy Assistant's own " +
        "retrieval-augmented pipeline. Returns an answer grounded only in the policy documents, with numbered " +
        "citations [1], [2] and their sources. Says so when the policies don't cover the question.")]
    public async Task<string> AskPolicy(
        [Description("The employee's question, e.g. 'Can I carry over unused vacation days to next year?'.")]
        string question,
        [Description("Tenant (company) id. Omit to use the default tenant.")]
        string? tenant = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveTenant(tenant, out var resolved, out var error))
        {
            return error;
        }

        try
        {
            var answer = await api.AskAsync(resolved, question, cancellationToken);
            var sb = new StringBuilder(answer.Answer.Trim()).Append('\n');

            if (answer.Citations.Count > 0)
            {
                sb.Append("\nSources:\n");
                foreach (var c in answer.Citations)
                {
                    sb.Append($"[{c.Number}] {c.Title}")
                      .Append(c.Section is null ? "" : $" — {c.Section}")
                      .Append($" ({c.FileName}, {Pages(c.PageStart, c.PageEnd)})\n");
                }
            }

            if (answer.Found && !answer.Grounded)
            {
                sb.Append("\nWarning: the answer has no valid citations; verify it against the sources above.\n");
            }

            sb.Append($"\nanswerId: {answer.AnswerId}");
            return sb.ToString();
        }
        catch (HrApiException e)
        {
            return Explain(e);
        }
    }

    private bool TryResolveTenant(string? requested, out string tenant, out string error)
    {
        var settings = options.Value;
        tenant = string.IsNullOrWhiteSpace(requested) ? settings.DefaultTenant : requested.Trim();
        error = string.Empty;

        if (settings.EffectiveTenants.Contains(tenant, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        error = $"Error: tenant '{tenant}' is not available to this MCP server. Allowed: {string.Join(", ", settings.EffectiveTenants)}.";
        return false;
    }

    private static string Pages(int start, int end) => start == end ? $"p. {start}" : $"pp. {start}-{end}";

    private static string Explain(HrApiException e) => e.StatusCode switch
    {
        401 or 403 => "Error: the HR Policy API rejected the MCP server's credentials (check HrApi settings).",
        429 => "Error: rate limit reached. Wait a minute and try again.",
        _ => $"Error: {e.Message}",
    };
}
