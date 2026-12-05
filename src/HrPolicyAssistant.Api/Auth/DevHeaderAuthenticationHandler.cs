using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.Auth;

/// <summary>
/// Local-development authentication: X-Dev-Tenant / X-Dev-User / X-Dev-Roles headers become claims.
/// Lets you demo multi-tenancy (switch tenant in the UI) without an Entra app registration.
/// Program.cs refuses to start with this handler outside the Development environment.
/// </summary>
public sealed class DevHeaderAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<AuthOptions> authOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "DevHeaders";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var tenant = Request.Headers["X-Dev-Tenant"].ToString();
        var user = Request.Headers["X-Dev-User"].ToString();

        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(authOptions.Value.TenantClaim, tenant),
            new(authOptions.Value.UserIdClaim, user),
            new("name", user),
        };

        foreach (var role in Request.Headers["X-Dev-Roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            claims.Add(new Claim(Roles.RoleClaim, role));
        }

        var identity = new ClaimsIdentity(claims, SchemeName, nameType: "name", roleType: Roles.RoleClaim);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
