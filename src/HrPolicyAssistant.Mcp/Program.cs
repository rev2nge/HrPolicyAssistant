using HrPolicyAssistant.Mcp;
using Microsoft.Extensions.Options;

// Two transports, same tools:
//   --stdio  → for Claude Desktop and other clients that launch the server as a local process;
//   default  → Streamable HTTP at /mcp (Docker, Claude Code, VS Code, remote agents).
if (args.Contains("--stdio"))
{
    // The client starts the process from any working directory, so read appsettings.json next to the binary.
    var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
    });
    // stdout carries the MCP protocol; anything else written there breaks the client. Logs go to stderr.
    host.Logging.ClearProviders();
    host.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

    AddHrPolicyApi(host.Services, host.Configuration);
    host.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithToolsFromAssembly();

    await host.Build().RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
AddHrPolicyApi(builder.Services, builder.Configuration);
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly();

var app = builder.Build();
app.MapGet("/alive", () => Results.Ok());
app.MapMcp("/mcp");
app.Run();

static void AddHrPolicyApi(IServiceCollection services, IConfiguration configuration)
{
    services.Configure<HrApiOptions>(configuration.GetSection(HrApiOptions.Section));
    services.AddHttpClient<HrPolicyApiClient>((sp, http) =>
    {
        var options = sp.GetRequiredService<IOptions<HrApiOptions>>().Value;
        http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds); // local CPU LLMs can be slow
    });
}
