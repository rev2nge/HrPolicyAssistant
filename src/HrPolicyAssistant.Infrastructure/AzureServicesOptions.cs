namespace HrPolicyAssistant.Infrastructure;

/// <summary>
/// Endpoints for every Azure dependency. Keys/connection strings are optional and meant for local
/// development only — in Azure every service is reached with the app's managed identity.
/// </summary>
public sealed class AzureServicesOptions
{
    public const string Section = "Azure";

    /// <summary>Client id of a user-assigned managed identity; leave empty for system-assigned / developer login.</summary>
    public string? ManagedIdentityClientId { get; set; }

    public OpenAISettings OpenAI { get; set; } = new();
    public SearchSettings Search { get; set; } = new();
    public EndpointSettings DocumentIntelligence { get; set; } = new();
    public StorageSettings Storage { get; set; } = new();
    public ServiceBusSettings ServiceBus { get; set; } = new();

    public class EndpointSettings
    {
        public string Endpoint { get; set; } = string.Empty;
        public string? ApiKey { get; set; }
    }

    public sealed class OpenAISettings : EndpointSettings
    {
        /// <summary>
        /// Optional full base URL of any OpenAI-compatible server, used as-is instead of "{Endpoint}/openai/v1/".
        /// Example: http://ollama:11434/v1/ to run fully locally and for free. Deployment names are then model names.
        /// </summary>
        public string? BaseUrl { get; set; }

        /// <summary>
        /// Optional OpenAI-compatible base URL used for chat only, e.g. https://api.anthropic.com/v1/ for Claude.
        /// Embeddings keep using BaseUrl / Endpoint, so the search index does not need rebuilding.
        /// </summary>
        public string? ChatBaseUrl { get; set; }

        public string? ChatApiKey { get; set; }

        public string ChatDeployment { get; set; } = "chat";
        public string EmbeddingDeployment { get; set; } = "embedding";
    }

    public sealed class SearchSettings : EndpointSettings
    {
        public string IndexName { get; set; } = "hr-policy-chunks";
        public string SemanticConfiguration { get; set; } = "default";
        public bool ProvisionIndexOnStartup { get; set; } = true;
    }

    public sealed class StorageSettings
    {
        public string? ConnectionString { get; set; }
        public string BlobServiceUri { get; set; } = string.Empty;
    }

    public sealed class ServiceBusSettings
    {
        public string? ConnectionString { get; set; }
        public string FullyQualifiedNamespace { get; set; } = string.Empty;
    }
}
