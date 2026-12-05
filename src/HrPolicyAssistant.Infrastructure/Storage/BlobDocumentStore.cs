using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using HrPolicyAssistant.Core.Ingestion;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Infrastructure.Storage;

public sealed class BlobDocumentStore(BlobServiceClient blobService, IOptions<IngestionOptions> options)
{
    private BlobContainerClient Container => blobService.GetBlobContainerClient(options.Value.BlobContainer);

    public static string BlobNameFor(string tenantId, Guid documentId) => $"{tenantId}/{documentId:N}.pdf";

    public Task EnsureContainerAsync(CancellationToken cancellationToken) =>
        Container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

    public async Task UploadAsync(string blobName, Stream content, CancellationToken cancellationToken)
    {
        var blob = Container.GetBlobClient(blobName);
        await blob.UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/pdf" },
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }, // never overwrite silently
        }, cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(string blobName, CancellationToken cancellationToken)
    {
        var blob = Container.GetBlobClient(blobName);
        try
        {
            return await blob.OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new PermanentIngestionException($"Blob {blobName} not found.", ex);
        }
    }

    public Task DeleteAsync(string blobName, CancellationToken cancellationToken) =>
        Container.GetBlobClient(blobName).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
}
