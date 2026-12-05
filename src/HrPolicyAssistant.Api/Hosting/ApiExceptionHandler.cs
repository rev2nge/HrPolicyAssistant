using System.ClientModel;
using Azure;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Diagnostics;

namespace HrPolicyAssistant.Api.Hosting;

/// <summary>Maps known failures to ProblemDetails without leaking internals (no stack traces, no upstream messages).</summary>
public sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetails,
    IHostEnvironment environment,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Forbidden"),
            // Azure OpenAI / AI Search throttling after the SDK's own retries.
            ClientResultException { Status: 429 } => (StatusCodes.Status503ServiceUnavailable, "The AI service is busy, please retry shortly."),
            RequestFailedException { Status: 429 } => (StatusCodes.Status503ServiceUnavailable, "The search service is busy, please retry shortly."),
            // The file is already stored; uploading it again (or "Re-index") re-queues it once the queue is back.
            ServiceBusException => (StatusCodes.Status503ServiceUnavailable, "The ingestion queue is unavailable. The file is saved — upload it again or use Re-index in a minute."),
            InvalidOperationException e when e.Message.EndsWith("is not configured.", StringComparison.Ordinal) =>
                // The setting name helps locally; in other environments it would only describe the internals.
                (StatusCodes.Status503ServiceUnavailable, environment.IsDevelopment() ? $"Server configuration error: {e.Message}" : "Service unavailable"),
            OperationCanceledException when httpContext.RequestAborted.IsCancellationRequested => (499, "Client closed request"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error"),
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }

        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            httpContext.Response.Headers.RetryAfter = "5";
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = status, Title = title },
        });
    }
}
