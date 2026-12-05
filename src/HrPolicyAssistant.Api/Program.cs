using System.Text.Json;
using System.Text.Json.Serialization;
using HrPolicyAssistant.Api.Auth;
using HrPolicyAssistant.Api.Contracts;
using HrPolicyAssistant.Api.Endpoints;
using HrPolicyAssistant.Api.Hosting;
using HrPolicyAssistant.Api.RateLimiting;
using HrPolicyAssistant.Infrastructure;
using HrPolicyAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

const long MaxRequestBytes = 25 * 1024 * 1024;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxRequestBytes);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = MaxRequestBytes);

builder.Services.AddHrPolicyAssistant(builder.Configuration);
builder.Services.AddAppAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddAppRateLimiting(builder.Configuration);
builder.Services.Configure<PrivacyOptions>(builder.Configuration.GetSection(PrivacyOptions.Section));

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

builder.Services.AddCors(o => o.AddDefaultPolicy(policy => policy
    .WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Retry-After", "Location")));

builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("postgres");
builder.Services.AddHostedService<StartupInitializer>();
builder.Services.AddHostedService<RetentionService>();

var app = builder.Build();

app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter(); // after auth: partitions are keyed by tenant/user claims

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Liveness: the process answers. Readiness: dependencies (PostgreSQL) are reachable.
// Keeping them apart avoids restart loops when only the database is down.
app.MapHealthChecks("/alive", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous().DisableRateLimiting();
app.MapHealthChecks("/health").AllowAnonymous().DisableRateLimiting();

app.MapGet("/api/me", (ICurrentUser user, HttpContext http) =>
        Results.Ok(new MeResponse(user.TenantId, http.User.IsInRole(Roles.HrAdmin))))
    .WithTags("Auth")
    .RequireAuthorization(Policies.Employee);

app.MapDocumentEndpoints();
app.MapChatEndpoints();
app.MapFeedbackEndpoints();
app.MapPrivacyEndpoints();

app.Run();

// Exposed for WebApplicationFactory-based integration tests.
public partial class Program
{
}
