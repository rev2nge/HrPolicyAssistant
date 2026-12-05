using HrPolicyAssistant.Infrastructure;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Hosting;

// No Application Insights SDK in the worker on purpose: without it, ILogger output is forwarded to the
// Functions host, and in Azure the host sends it to Application Insights (APPLICATIONINSIGHTS_CONNECTION_STRING).
// Locally / in Docker the same logs simply appear in the container output.
var builder = FunctionsApplication.CreateBuilder(args);

builder.Services.AddHrPolicyAssistant(builder.Configuration);

builder.Build().Run();
