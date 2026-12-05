using HrPolicyAssistant.Core.Domain;
using HrPolicyAssistant.Infrastructure;
using HrPolicyAssistant.Infrastructure.Persistence;
using HrPolicyAssistant.Infrastructure.Search;
using HrPolicyAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Api.Hosting;

/// <summary>Creates the DB schema, the search index and the blob container on startup (all idempotent).</summary>
public sealed class StartupInitializer(
    IServiceProvider services,
    IOptions<AzureServicesOptions> azure,
    ILogger<StartupInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await services.InitializeDatabaseAsync(cancellationToken);

        try
        {
            await services.GetRequiredService<BlobDocumentStore>().EnsureContainerAsync(cancellationToken);

            if (azure.Value.Search.ProvisionIndexOnStartup)
            {
                await services.GetRequiredService<SearchIndexProvisioner>().EnsureIndexAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Don't crash the API: /health stays reachable and the problem is visible in logs.
            logger.LogCritical(ex, "Failed to provision Azure resources (blob container / search index)");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class PrivacyOptions
{
    public const string Section = "Privacy";

    /// <summary>Questions/answers (already redacted) are kept this long for feedback and debugging, then deleted.</summary>
    public int AnswerRetentionDays { get; set; } = 30;

    /// <summary>Unreviewed eval candidates expire too; approved cases are curated test data and are kept.</summary>
    public int UnreviewedEvalCaseRetentionDays { get; set; } = 90;
}

/// <summary>Storage limitation (GDPR art. 5(1)(e)) as code: periodic hard delete of old interaction data.</summary>
public sealed class RetentionService(IServiceProvider services, IOptions<PrivacyOptions> options, ILogger<RetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                await PurgeAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Retention purge failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PurgeAsync(CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var answerCutoff = DateTimeOffset.UtcNow.AddDays(-options.Value.AnswerRetentionDays);
        var caseCutoff = DateTimeOffset.UtcNow.AddDays(-options.Value.UnreviewedEvalCaseRetentionDays);

        // Feedback rows go with their answers (ON DELETE CASCADE); eval cases keep the redacted question (SET NULL).
        var answers = await db.Answers.Where(a => a.CreatedAt < answerCutoff).ExecuteDeleteAsync(ct);
        var cases = await db.EvalCases
            .Where(c => c.CreatedAt < caseCutoff &&
                        (c.Status == EvalCaseStatus.NeedsLabel || c.Status == EvalCaseStatus.PendingReview || c.Status == EvalCaseStatus.Rejected))
            .ExecuteDeleteAsync(ct);

        if (answers + cases > 0)
        {
            logger.LogInformation("Retention purge removed {Answers} answers and {Cases} unreviewed eval cases", answers, cases);
        }
    }
}
