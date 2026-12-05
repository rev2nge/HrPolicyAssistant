using Azure;
using Azure.AI.DocumentIntelligence;
using HrPolicyAssistant.Core.Ingestion;

namespace HrPolicyAssistant.Infrastructure.Ingestion;

/// <summary>
/// prebuilt-layout with Markdown output: we get headings (#, ##), tables and page breaks,
/// which is exactly what the structure-aware chunker needs. Plain "read" OCR is cheaper
/// but loses headings, and section boundaries matter a lot for policy documents.
/// </summary>
public sealed class DocumentIntelligenceExtractor(DocumentIntelligenceClient client) : IDocumentTextExtractor
{
    private const string LayoutModel = "prebuilt-layout";

    public async Task<ExtractedDocument> ExtractAsync(Stream pdf, CancellationToken cancellationToken)
    {
        var bytes = await BinaryData.FromStreamAsync(pdf, cancellationToken);

        var options = new AnalyzeDocumentOptions(LayoutModel, bytes)
        {
            OutputContentFormat = DocumentContentFormat.Markdown,
        };

        try
        {
            var operation = await client.AnalyzeDocumentAsync(WaitUntil.Completed, options, cancellationToken);
            var result = operation.Value;

            if (string.IsNullOrWhiteSpace(result.Content))
            {
                throw new PermanentIngestionException("Document Intelligence returned no text (empty or image-only PDF without OCR-able content).");
            }

            return new ExtractedDocument(result.Content, result.Pages.Count);
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 415)
        {
            // Corrupt, encrypted or unsupported file: retrying will not help.
            throw new PermanentIngestionException($"Document Intelligence rejected the file: {ex.ErrorCode}", ex);
        }
    }
}
