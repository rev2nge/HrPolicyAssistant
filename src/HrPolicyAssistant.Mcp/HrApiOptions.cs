namespace HrPolicyAssistant.Mcp;

/// <summary>How the MCP server reaches and authenticates to the HR Policy Assistant API.</summary>
public sealed class HrApiOptions
{
    public const string Section = "HrApi";

    public string BaseUrl { get; set; } = "http://localhost:5080/";

    /// <summary>Tenant used when a tool call doesn't name one.</summary>
    public string DefaultTenant { get; set; } = "northwind";

    /// <summary>
    /// Tenants an agent may pass to the tools. Empty = only <see cref="DefaultTenant"/>.
    /// The model chooses tool arguments, so the tenant it may "ask for" must be restricted here, not trusted.
    /// </summary>
    public string[] AllowedTenants { get; set; } = [];

    /// <summary>Identity sent with dev header auth (X-Dev-User). Shows up hashed in the API's records.</summary>
    public string User { get; set; } = "mcp-agent";

    /// <summary>
    /// Bearer token for a deployed API (Entra ID). When set, dev headers are not sent and the API takes the
    /// tenant from the token, so the tool's tenant argument cannot widen access.
    /// </summary>
    public string? BearerToken { get; set; }

    public int TimeoutSeconds { get; set; } = 300;

    public IReadOnlyCollection<string> EffectiveTenants =>
        AllowedTenants.Length > 0 ? AllowedTenants : [DefaultTenant];
}
