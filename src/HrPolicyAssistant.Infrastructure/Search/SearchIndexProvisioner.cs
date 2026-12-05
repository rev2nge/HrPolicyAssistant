using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Infrastructure.Search;

/// <summary>Index schema as code. CreateOrUpdate is idempotent, so it is safe to run on every API start.</summary>
public sealed class SearchIndexProvisioner(
    SearchIndexClient indexClient,
    IOptions<AzureServicesOptions> azure,
    IOptions<Core.Ingestion.IngestionOptions> ingestion,
    ILogger<SearchIndexProvisioner> logger)
{
    private const string VectorProfile = "hnsw-cosine";
    private const string VectorAlgorithm = "hnsw";

    public async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        var settings = azure.Value.Search;
        var index = BuildIndex(settings.IndexName, settings.SemanticConfiguration, ingestion.Value.EmbeddingDimensions);
        await indexClient.CreateOrUpdateIndexAsync(index, cancellationToken: cancellationToken);
        logger.LogInformation("Search index {IndexName} is up to date", settings.IndexName);
    }

    public static SearchIndex BuildIndex(string name, string semanticConfiguration, int dimensions) => new(name)
    {
        Fields =
        {
            new SimpleField("id", SearchFieldDataType.String) { IsKey = true, IsFilterable = true },
            new SimpleField("tenantId", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("documentId", SearchFieldDataType.String) { IsFilterable = true },
            new SearchableField("title") { IsFilterable = true },
            new SimpleField("fileName", SearchFieldDataType.String) { IsFilterable = true },
            new SimpleField("chunkIndex", SearchFieldDataType.Int32) { IsFilterable = true, IsSortable = true },
            new SimpleField("pageStart", SearchFieldDataType.Int32),
            new SimpleField("pageEnd", SearchFieldDataType.Int32),
            new SearchableField("sectionHeading"),

            // The corpus is English; Microsoft's English analyzer adds lemmatisation ("days" ~ "day").
            // Questions in other languages are still served by the vector half of the hybrid query.
            new SearchableField("content") { AnalyzerName = LexicalAnalyzerName.EnMicrosoft },

            // Not retrievable: we never need vectors back, which also keeps responses small.
            new VectorSearchField("contentVector", dimensions, VectorProfile) { IsHidden = true },
        },
        VectorSearch = new VectorSearch
        {
            Profiles = { new VectorSearchProfile(VectorProfile, VectorAlgorithm) },
            Algorithms =
            {
                new HnswAlgorithmConfiguration(VectorAlgorithm)
                {
                    Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine },
                },
            },
        },
        SemanticSearch = new SemanticSearch
        {
            Configurations =
            {
                new SemanticConfiguration(semanticConfiguration, new SemanticPrioritizedFields
                {
                    TitleField = new SemanticField("title"),
                    ContentFields = { new SemanticField("content") },
                    KeywordsFields = { new SemanticField("sectionHeading") },
                }),
            },
        },
    };
}
