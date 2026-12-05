using System.ClientModel;
using Azure;
using System.ClientModel.Primitives;
using Azure.AI.DocumentIntelligence;
using Azure.Core;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Storage.Blobs;
using HrPolicyAssistant.Core.Chunking;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Core.Privacy;
using HrPolicyAssistant.Core.Rag;
using HrPolicyAssistant.Infrastructure.FeedbackLoop;
using HrPolicyAssistant.Infrastructure.Ingestion;
using HrPolicyAssistant.Infrastructure.Messaging;
using HrPolicyAssistant.Infrastructure.Persistence;
using HrPolicyAssistant.Infrastructure.Rag;
using HrPolicyAssistant.Infrastructure.Search;
using HrPolicyAssistant.Infrastructure.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers everything shared by the API and the Functions host. All Azure clients are lazy singletons.</summary>
    public static IServiceCollection AddHrPolicyAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AzureServicesOptions>(configuration.GetSection(AzureServicesOptions.Section));
        services.Configure<RagOptions>(configuration.GetSection(RagOptions.Section));
        services.Configure<IngestionOptions>(configuration.GetSection(IngestionOptions.Section));
        services.Configure<ChunkingOptions>(configuration.GetSection("Chunking"));
        services.Configure<PiiRedactionOptions>(configuration.GetSection("Privacy:Redaction"));

        AddCore(services, configuration);
        AddAzureClients(services);

        services.AddAppDatabase(configuration);

        services.AddSingleton<IRetriever, AzureSearchRetriever>();
        services.AddSingleton<SearchIndexWriter>();
        services.AddSingleton<SearchIndexProvisioner>();
        services.AddSingleton<BlobDocumentStore>();
        services.AddSingleton<IngestionPublisher>();
        services.AddSingleton<IDocumentTextExtractor, DocumentIntelligenceExtractor>();
        services.AddScoped<IngestionPipeline>();
        services.AddScoped<RagAnswerService>();
        services.AddScoped<FeedbackService>();

        return services;
    }

    private static void AddCore(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ITokenCounter>(_ => new TiktokenTokenCounter());
        services.AddSingleton(sp => new MarkdownChunker(
            sp.GetRequiredService<ITokenCounter>(),
            sp.GetRequiredService<IOptions<ChunkingOptions>>().Value));
        services.AddSingleton(sp => new PromptBuilder(
            sp.GetRequiredService<ITokenCounter>(),
            sp.GetRequiredService<IOptions<RagOptions>>().Value.MaxContextTokens));
        services.AddSingleton<IPiiRedactor>(sp =>
            new RegexPiiRedactor(sp.GetRequiredService<IOptions<PiiRedactionOptions>>().Value));
        services.AddSingleton<IPseudonymizer>(_ =>
            new HmacPseudonymizer(configuration["Privacy:PseudonymizationKey"] ?? string.Empty));
    }

    private static void AddAzureClients(IServiceCollection services)
    {
        services.AddSingleton<TokenCredential>(sp =>
        {
            var clientId = Settings(sp).ManagedIdentityClientId;
            return new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = string.IsNullOrWhiteSpace(clientId) ? null : clientId,
            });
        });

        // Azure OpenAI via the official OpenAI SDK on the v1 endpoint ({resource}/openai/v1/), wrapped in
        // Microsoft.Extensions.AI abstractions: the RAG code depends on IChatClient / IEmbeddingGenerator only,
        // so it is testable with fakes and the provider can be swapped.
        services
            .AddChatClient(sp =>
            {
                var settings = Settings(sp).OpenAI;
                // Optional separate OpenAI-compatible endpoint for chat only (e.g. Claude via
                // https://api.anthropic.com/v1/) while embeddings stay on the main connection.
                if (!string.IsNullOrWhiteSpace(settings.ChatBaseUrl))
                {
                    var chatOptions = new global::OpenAI.OpenAIClientOptions
                    {
                        Endpoint = RequireUri(settings.ChatBaseUrl, "Azure:OpenAI:ChatBaseUrl"),
                        NetworkTimeout = TimeSpan.FromMinutes(5),
                    };
                    var chatKey = string.IsNullOrWhiteSpace(settings.ChatApiKey) ? "local" : settings.ChatApiKey;
                    return new global::OpenAI.Chat.ChatClient(settings.ChatDeployment, new ApiKeyCredential(chatKey), chatOptions)
                        .AsIChatClient();
                }

                var (auth, options) = OpenAIConnection(sp);
                var client = auth.ApiKey is not null
                    ? new global::OpenAI.Chat.ChatClient(settings.ChatDeployment, auth.ApiKey, options)
                    : new global::OpenAI.Chat.ChatClient(settings.ChatDeployment, auth.TokenPolicy!, options);
                return client.AsIChatClient();
            })
            // Traces/metrics (latency, token usage) without prompt or completion text.
            .UseOpenTelemetry(configure: c => c.EnableSensitiveData = false);

        services.AddEmbeddingGenerator(sp =>
        {
            var settings = Settings(sp).OpenAI;
            var (auth, options) = OpenAIConnection(sp);
            var client = auth.ApiKey is not null
                ? new global::OpenAI.Embeddings.EmbeddingClient(settings.EmbeddingDeployment, auth.ApiKey, options)
                : new global::OpenAI.Embeddings.EmbeddingClient(settings.EmbeddingDeployment, auth.TokenPolicy!, options);
            return client.AsIEmbeddingGenerator();
        });

        services.AddSingleton(sp =>
        {
            var settings = Settings(sp).Search;
            var endpoint = RequireUri(settings.Endpoint, "Azure:Search:Endpoint");
            return string.IsNullOrWhiteSpace(settings.ApiKey)
                ? new SearchIndexClient(endpoint, sp.GetRequiredService<TokenCredential>())
                : new SearchIndexClient(endpoint, new AzureKeyCredential(settings.ApiKey));
        });
        services.AddSingleton<SearchClient>(sp =>
            sp.GetRequiredService<SearchIndexClient>().GetSearchClient(Settings(sp).Search.IndexName));

        services.AddSingleton(sp =>
        {
            var settings = Settings(sp).DocumentIntelligence;
            var endpoint = RequireUri(settings.Endpoint, "Azure:DocumentIntelligence:Endpoint");
            return string.IsNullOrWhiteSpace(settings.ApiKey)
                ? new DocumentIntelligenceClient(endpoint, sp.GetRequiredService<TokenCredential>())
                : new DocumentIntelligenceClient(endpoint, new AzureKeyCredential(settings.ApiKey));
        });

        services.AddSingleton(sp =>
        {
            var settings = Settings(sp).Storage;
            return !string.IsNullOrWhiteSpace(settings.ConnectionString)
                ? new BlobServiceClient(settings.ConnectionString) // Azurite locally
                : new BlobServiceClient(RequireUri(settings.BlobServiceUri, "Azure:Storage:BlobServiceUri"), sp.GetRequiredService<TokenCredential>());
        });

        services.AddSingleton(sp =>
        {
            var settings = Settings(sp).ServiceBus;
            return !string.IsNullOrWhiteSpace(settings.ConnectionString)
                ? new ServiceBusClient(settings.ConnectionString) // Service Bus emulator locally
                : new ServiceBusClient(settings.FullyQualifiedNamespace, sp.GetRequiredService<TokenCredential>());
        });
        services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>()
            .CreateSender(sp.GetRequiredService<IOptions<IngestionOptions>>().Value.QueueName));
    }

    private const string CognitiveServicesScope = "https://cognitiveservices.azure.com/.default";

    private sealed record OpenAIAuth(ApiKeyCredential? ApiKey, BearerTokenPolicy? TokenPolicy);

    /// <summary>
    /// Azure OpenAI v1 endpoint with an API key (local dev) or Entra ID token, or — when BaseUrl is set —
    /// any OpenAI-compatible server such as Ollama.
    /// </summary>
    private static (OpenAIAuth Auth, global::OpenAI.OpenAIClientOptions Options) OpenAIConnection(IServiceProvider sp)
    {
        var settings = Settings(sp).OpenAI;

        if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            var baseUrl = RequireUri(settings.BaseUrl, "Azure:OpenAI:BaseUrl");
            // Local servers ignore the key, but the SDK requires a non-empty one.
            var key = string.IsNullOrWhiteSpace(settings.ApiKey) ? "local" : settings.ApiKey;
            return (new OpenAIAuth(new ApiKeyCredential(key), null), new global::OpenAI.OpenAIClientOptions { Endpoint = baseUrl, NetworkTimeout = TimeSpan.FromMinutes(10) });
        }

        var endpoint = RequireUri(settings.Endpoint, "Azure:OpenAI:Endpoint");
        var options = new global::OpenAI.OpenAIClientOptions { Endpoint = new Uri(endpoint, "/openai/v1/") };

        var auth = string.IsNullOrWhiteSpace(settings.ApiKey)
            ? new OpenAIAuth(null, new BearerTokenPolicy(sp.GetRequiredService<TokenCredential>(), CognitiveServicesScope))
            : new OpenAIAuth(new ApiKeyCredential(settings.ApiKey), null);

        return (auth, options);
    }

    private static AzureServicesOptions Settings(IServiceProvider sp) =>
        sp.GetRequiredService<IOptions<AzureServicesOptions>>().Value;

    private static Uri RequireUri(string value, string key) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? uri
            : throw new InvalidOperationException($"{key} is not configured.");
}
