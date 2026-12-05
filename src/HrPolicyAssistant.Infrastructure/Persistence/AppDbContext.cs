using HrPolicyAssistant.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace HrPolicyAssistant.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<PolicyDocument> Documents => Set<PolicyDocument>();
    public DbSet<AnswerRecord> Answers => Set<AnswerRecord>();
    public DbSet<Feedback> Feedback => Set<Feedback>();
    public DbSet<EvalCase> EvalCases => Set<EvalCase>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PolicyDocument>(e =>
        {
            e.ToTable("policy_documents");
            e.HasKey(x => x.Id);
            e.Property(x => x.TenantId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.BlobName).HasMaxLength(200).IsRequired();
            e.Property(x => x.ContentSha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.UploadedByHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.ContentSha256 }).IsUnique(); // same PDF uploaded twice → 409
        });

        modelBuilder.Entity<AnswerRecord>(e =>
        {
            e.ToTable("answers");
            e.HasKey(x => x.Id);
            e.Property(x => x.TenantId).HasMaxLength(64).IsRequired();
            e.Property(x => x.UserHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.QuestionRedacted).HasMaxLength(2000).IsRequired();
            e.Property(x => x.AnswerRedacted).HasMaxLength(8000).IsRequired();
            e.Property(x => x.Model).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt); // retention job
        });

        modelBuilder.Entity<Feedback>(e =>
        {
            e.ToTable("feedback");
            e.HasKey(x => x.Id);
            e.Property(x => x.TenantId).HasMaxLength(64).IsRequired();
            e.Property(x => x.UserHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Rating).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.CommentRedacted).HasMaxLength(2000);
            e.Property(x => x.CorrectedAnswerRedacted).HasMaxLength(4000);
            e.HasIndex(x => new { x.AnswerId, x.UserHash }).IsUnique(); // one vote per user per answer (upsert)
            e.HasOne<AnswerRecord>().WithMany().HasForeignKey(x => x.AnswerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EvalCase>(e =>
        {
            e.ToTable("eval_cases");
            e.HasKey(x => x.Id);
            e.Property(x => x.TenantId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Question).HasMaxLength(2000).IsRequired();
            e.Property(x => x.ReferenceAnswer).HasMaxLength(4000);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.Status });
            e.HasOne<Feedback>().WithMany().HasForeignKey(x => x.FeedbackId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
