using System.Security.Claims;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Core.Privacy;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>"Jwt" (Entra ID / any OIDC issuer) or "Dev" (headers, Development environment only).</summary>
    public string Mode { get; set; } = "Jwt";

    /// <summary>Claim that carries the tenant. "tid" for a multi-tenant Entra app; can be a custom claim.</summary>
    public string TenantClaim { get; set; } = "tid";

    public string UserIdClaim { get; set; } = "oid";

    public string Authority { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// Multi-tenant SaaS: Entra tenants (tid) that are onboarded. Required with a multi-tenant authority:
    /// without it any organisation with an Entra ID could sign in and create its own "tenant", so startup fails.
    /// </summary>
    public List<string> AllowedTenants { get; set; } = [];
}

public static class Roles
{
    public const string HrAdmin = "HrAdmin";
    public const string RoleClaim = "roles";
}

public static class Policies
{
    public const string Employee = nameof(Employee);
    public const string HrAdmin = nameof(HrAdmin);
}

public interface ICurrentUser
{
    string TenantId { get; }

    /// <summary>HMAC of tenant + user id. The raw user id is never stored.</summary>
    string UserHash { get; }
}

/// <summary>
/// The only place the tenant is read from: the authenticated principal. Request bodies and query strings
/// never carry a tenant id, so a user cannot ask for another tenant's documents by editing JSON.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor, IOptions<AuthOptions> options, IPseudonymizer pseudonymizer) : ICurrentUser
{
    private ClaimsPrincipal Principal =>
        accessor.HttpContext?.User ?? throw new InvalidOperationException("No HTTP context.");

    public string TenantId
    {
        get
        {
            var tenant = Principal.FindFirstValue(options.Value.TenantClaim);
            return TenantIds.IsValid(tenant)
                ? tenant!
                : throw new UnauthorizedAccessException("Token has no valid tenant claim.");
        }
    }

    public string UserHash
    {
        get
        {
            var userId = Principal.FindFirstValue(options.Value.UserIdClaim)
                ?? Principal.FindFirstValue("sub")
                ?? throw new UnauthorizedAccessException("Token has no user id claim.");
            return pseudonymizer.Hash(TenantId, userId);
        }
    }
}
