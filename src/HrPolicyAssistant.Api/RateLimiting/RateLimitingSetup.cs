using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using HrPolicyAssistant.Api.Auth;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.RateLimiting;

public sealed class RateLimitOptions
{
    public const string Section = "RateLimiting";

    /// <summary>Questions per user per minute (token bucket: allows a short burst, then a steady rate).</summary>
    public int AskPerUserPerMinute { get; set; } = 10;

    /// <summary>All requests per tenant per minute — protects the shared Azure OpenAI quota from one noisy tenant.</summary>
    public int TenantPerMinute { get; set; } = 300;

    public int UploadsPerTenantPerHour { get; set; } = 30;

    /// <summary>Retrieval-only calls per user per minute. Cheaper than /ask (embedding only), so the limit is higher;
    /// the eval runner (~120 calls) fits in one bucket and honours Retry-After beyond that.</summary>
    public int SearchPerUserPerMinute { get; set; } = 120;
}

public static class RateLimitPolicies
{
    public const string Ask = "ask";
    public const string Upload = "upload";
    public const string Search = "search";
}

/// <summary>
/// Two layers:
///  * global, per tenant (fixed window)  — fairness between tenants;
///  * per endpoint policy                — per user for /ask (LLM cost), per tenant for uploads (Document Intelligence cost).
/// Partition keys come from validated claims, so they cannot be spoofed by the client. Anonymous calls fall back to IP.
/// </summary>
public static class RateLimitingSetup
{
    public static IServiceCollection AddAppRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitOptions>(configuration.GetSection(RateLimitOptions.Section));

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                var options = Options(ctx);
                return RateLimitPartition.GetFixedWindowLimiter($"tenant:{TenantKey(ctx)}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.TenantPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });

            limiter.AddPolicy(RateLimitPolicies.Ask, ctx =>
            {
                var options = Options(ctx);
                return RateLimitPartition.GetTokenBucketLimiter($"user:{TenantKey(ctx)}:{UserKey(ctx)}", _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = options.AskPerUserPerMinute,
                    TokensPerPeriod = options.AskPerUserPerMinute,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
            });

            limiter.AddPolicy(RateLimitPolicies.Search, ctx =>
            {
                var options = Options(ctx);
                return RateLimitPartition.GetTokenBucketLimiter($"search:{TenantKey(ctx)}:{UserKey(ctx)}", _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = options.SearchPerUserPerMinute,
                    TokensPerPeriod = options.SearchPerUserPerMinute,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
            });

            limiter.AddPolicy(RateLimitPolicies.Upload, ctx =>
            {
                var options = Options(ctx);
                return RateLimitPartition.GetFixedWindowLimiter($"upload:{TenantKey(ctx)}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.UploadsPerTenantPerHour,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                });
            });

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await Results.Problem(
                        title: "Too many requests",
                        detail: "Rate limit exceeded. Please wait a moment and try again.",
                        statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(context.HttpContext);
            };
        });

        return services;
    }

    private static RateLimitOptions Options(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;

    private static string TenantKey(HttpContext ctx)
    {
        var claim = ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.TenantClaim;
        return ctx.User.FindFirstValue(claim) ?? $"anon:{ctx.Connection.RemoteIpAddress}";
    }

    private static string UserKey(HttpContext ctx)
    {
        var claim = ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.UserIdClaim;
        return ctx.User.FindFirstValue(claim) ?? ctx.User.FindFirstValue("sub") ?? $"ip:{ctx.Connection.RemoteIpAddress}";
    }
}
