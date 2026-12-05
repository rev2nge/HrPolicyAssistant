using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HrPolicyAssistant.Api.Auth;

public static class AuthSetup
{
    public static IServiceCollection AddAppAuthentication(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var auth = configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));

        if (string.Equals(auth.Mode, "Dev", StringComparison.OrdinalIgnoreCase))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Auth:Mode=Dev is only allowed in the Development environment.");
            }

            services.AddAuthentication(DevHeaderAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevHeaderAuthenticationHandler>(DevHeaderAuthenticationHandler.SchemeName, null);
        }
        else
        {
            // Fail closed at startup (the JwtBearer options lambda below runs lazily, on the first request):
            // with a multi-tenant authority and no allowlist, any organisation with an Entra ID could sign in,
            // create its own "tenant" and spend this deployment's AI quota.
            if (IsMultiTenantAuthority(auth.Authority) && auth.AllowedTenants.Count == 0)
            {
                throw new InvalidOperationException(
                    "Auth:AllowedTenants must list at least one Entra tenant id when Auth:Authority is multi-tenant (/organizations or /common).");
            }

            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.Authority = auth.Authority;
                    options.Audience = auth.Audience;
                    options.MapInboundClaims = false; // keep "tid", "oid", "roles" as-is
                    options.TokenValidationParameters.NameClaimType = "name";
                    options.TokenValidationParameters.RoleClaimType = Roles.RoleClaim;

                    if (IsMultiTenantAuthority(auth.Authority))
                    {
                        // With /organizations or /common the metadata issuer contains a "{tenantid}" placeholder,
                        // so the default issuer check would reject every token. Validate that the issuer belongs
                        // to the tenant in the token's own tid claim, and that the tenant is onboarded.
                        options.TokenValidationParameters.IssuerValidator = (issuer, token, _) =>
                            ValidateMultiTenantIssuer(issuer, token, auth.AllowedTenants);
                    }
                });
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Employee, p => p.RequireAuthenticatedUser().RequireClaim(auth.TenantClaim))
            .AddPolicy(Policies.HrAdmin, p => p.RequireAuthenticatedUser().RequireClaim(auth.TenantClaim).RequireRole(Roles.HrAdmin));

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        return services;
    }

    private static bool IsMultiTenantAuthority(string authority) =>
        authority.Contains("/organizations/", StringComparison.OrdinalIgnoreCase) ||
        authority.Contains("/common/", StringComparison.OrdinalIgnoreCase);

    private static string ValidateMultiTenantIssuer(string issuer, SecurityToken token, IReadOnlyCollection<string> allowedTenants)
    {
        if (token is JsonWebToken jwt &&
            jwt.TryGetPayloadValue("tid", out string tenantId) &&
            string.Equals(issuer, $"https://login.microsoftonline.com/{tenantId}/v2.0", StringComparison.OrdinalIgnoreCase) &&
            allowedTenants.Contains(tenantId, StringComparer.OrdinalIgnoreCase))
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException($"Issuer '{issuer}' is not accepted.");
    }
}
