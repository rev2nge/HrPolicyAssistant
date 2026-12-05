using System.Security.Cryptography;
using HrPolicyAssistant.Api.Auth;
using HrPolicyAssistant.Api.Contracts;
using HrPolicyAssistant.Api.RateLimiting;
using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Infrastructure.Messaging;
using HrPolicyAssistant.Infrastructure.Persistence;
using HrPolicyAssistant.Infrastructure.Search;
using HrPolicyAssistant.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.Endpoints;

public static class DocumentEndpoints
{
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/documents")
            .WithTags("Documents")
            .RequireAuthorization(Policies.HrAdmin);

        admin.MapPost("/", UploadAsync)
            // Bearer-token API (no cookies) → CSRF does not apply; antiforgery would only break multipart uploads.
            .DisableAntiforgery()
            .RequireRateLimiting(RateLimitPolicies.Upload)
            .Produces<DocumentDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        admin.MapGet("/", ListAsync);
        admin.MapGet("/{id:guid}", GetAsync);
        admin.MapDelete("/{id:guid}", DeleteAsync);
        admin.MapPost("/{id:guid}/reindex", ReindexAsync);

        // Employees need titles (not files or metadata) to point at "the right document" in 👎 feedback.
        app.MapGet("/api/documents/options", OptionsAsync)
            .WithTags("Documents")
            .RequireAuthorization(Policies.Employee);

        return app;
    }

    private static async Task<IResult> UploadAsync(
        IFormFile file,
        [FromForm] string? title,
        ICurrentUser user,
        AppDbContext db,
        BlobDocumentStore blobs,
        IngestionPublisher publisher,
        IOptions<IngestionOptions> options,
        CancellationToken ct)
    {
        if (file.Length == 0)
        {
            return Results.Problem("The file is empty.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (file.Length > options.Value.MaxUploadBytes)
        {
            return Results.Problem($"Max file size is {options.Value.MaxUploadBytes / (1024 * 1024)} MB.", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        await using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);

        // Content sniffing instead of trusting Content-Type / extension.
        if (buffer.Length < PdfMagic.Length || !buffer.GetBuffer().AsSpan(0, PdfMagic.Length).SequenceEqual(PdfMagic))
        {
            return Results.Problem("Only PDF files are accepted.", statusCode: StatusCodes.Status400BadRequest);
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        var tenantId = user.TenantId;

        var existing = await db.Documents.SingleOrDefaultAsync(d => d.TenantId == tenantId && d.ContentSha256 == sha256, ct);
        if (existing is not null)
        {
            if (existing.Status is DocumentStatus.Uploaded or DocumentStatus.Failed)
            {
                // A previous attempt stored the file but was never queued (queue down) or failed:
                // uploading the same file again simply retries ingestion instead of returning 409.
                existing.ResetForReindex();
                await db.SaveChangesAsync(ct);
                await publisher.PublishAsync(new IngestionMessage(existing.Id, tenantId, sha256), ct);
                return Results.Accepted($"/api/documents/{existing.Id}", DocumentDto.From(existing));
            }

            return Results.Problem("This exact file has already been uploaded.", statusCode: StatusCodes.Status409Conflict);
        }

        var documentId = Guid.CreateVersion7();
        var fileName = SafeFileName(file.FileName);
        var document = new PolicyDocument
        {
            Id = documentId,
            TenantId = tenantId,
            Title = CleanTitle(title) ?? Path.GetFileNameWithoutExtension(fileName),
            FileName = fileName,
            BlobName = BlobDocumentStore.BlobNameFor(tenantId, documentId),
            SizeBytes = buffer.Length,
            ContentSha256 = sha256,
            UploadedByHash = user.UserHash,
        };

        buffer.Position = 0;
        await blobs.UploadAsync(document.BlobName, buffer, ct);

        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);

        // If this publish fails the document stays "Uploaded" and can be re-queued with /reindex.
        // A transactional outbox would close that gap; see README → "What I'd do next".
        await publisher.PublishAsync(new IngestionMessage(document.Id, tenantId, sha256), ct);

        return Results.Accepted($"/api/documents/{document.Id}", DocumentDto.From(document));
    }

    private static async Task<IResult> ListAsync(ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var documents = await db.Documents
            .AsNoTracking()
            .Where(d => d.TenantId == tenantId)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(ct);
        return Results.Ok(documents.Select(DocumentDto.From));
    }

    private static async Task<IResult> OptionsAsync(ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var options = await db.Documents
            .AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.Status == DocumentStatus.Indexed)
            .OrderBy(d => d.Title)
            .Select(d => new DocumentOption(d.Id, d.Title))
            .ToListAsync(ct);
        return Results.Ok(options);
    }

    private static async Task<IResult> GetAsync(Guid id, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId, ct);
        return document is null ? Results.NotFound() : Results.Ok(DocumentDto.From(document));
    }

    /// <summary>Hard delete everywhere: search index, blob, database row. This is also the "right to erasure" path for a document.</summary>
    private static async Task<IResult> DeleteAsync(
        Guid id, ICurrentUser user, AppDbContext db, SearchIndexWriter index, BlobDocumentStore blobs, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId, ct);
        if (document is null)
        {
            return Results.NotFound();
        }

        await index.DeleteChunksAsync(tenantId, document.Id, fromChunkIndex: 0, ct);
        await blobs.DeleteAsync(document.BlobName, ct);
        db.Documents.Remove(document);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReindexAsync(
        Guid id, ICurrentUser user, AppDbContext db, IngestionPublisher publisher, CancellationToken ct)
    {
        var tenantId = user.TenantId;
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == id && d.TenantId == tenantId, ct);
        if (document is null)
        {
            return Results.NotFound();
        }

        document.ResetForReindex();
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(new IngestionMessage(document.Id, tenantId, document.ContentSha256), ct);
        return Results.Accepted($"/api/documents/{document.Id}", DocumentDto.From(document));
    }

    private static string SafeFileName(string raw)
    {
        var name = Path.GetFileName(raw.Replace('\\', '/'));
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0)
        {
            name = "document.pdf";
        }

        return name.Length <= 200 ? name : name[..200];
    }

    private static string? CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var cleaned = new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= 300 ? cleaned : cleaned[..300];
    }
}
