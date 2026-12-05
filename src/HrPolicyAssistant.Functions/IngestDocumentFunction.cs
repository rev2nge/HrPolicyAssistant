using System.Text.Json;
using Azure.Messaging.ServiceBus;
using HrPolicyAssistant.Core.Ingestion;
using HrPolicyAssistant.Infrastructure.Ingestion;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Functions;

/// <summary>
/// Service Bus → ingestion pipeline. Messages are settled explicitly:
///  * success                         → Complete
///  * permanent error (bad PDF, etc.) → mark document Failed + Dead-letter immediately (no pointless retries)
///  * transient error (429, timeout)  → Abandon → redelivered with the queue's retry policy;
///                                      on the last delivery the document is marked Failed and the message lands in the DLQ.
/// </summary>
public sealed class IngestDocumentFunction(
    IngestionPipeline pipeline,
    IOptions<IngestionOptions> options,
    ILogger<IngestDocumentFunction> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Function(nameof(IngestDocument))]
    public async Task IngestDocument(
        [ServiceBusTrigger("%Ingestion:QueueName%", Connection = "ServiceBus", AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken)
    {
        IngestionMessage? payload;
        try
        {
            payload = message.Body.ToObjectFromJson<IngestionMessage>(Json);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Malformed ingestion message {MessageId}", message.MessageId);
            await actions.DeadLetterMessageAsync(message, deadLetterReason: "MalformedMessage", deadLetterErrorDescription: ex.Message, cancellationToken: cancellationToken);
            return;
        }

        if (payload is null || !TenantIds.IsValid(payload.TenantId))
        {
            await actions.DeadLetterMessageAsync(message, deadLetterReason: "InvalidPayload", cancellationToken: cancellationToken);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["DocumentId"] = payload.DocumentId,
            ["TenantId"] = payload.TenantId,
            ["DeliveryCount"] = message.DeliveryCount,
        });

        try
        {
            await pipeline.ProcessAsync(payload, cancellationToken);
            await actions.CompleteMessageAsync(message, cancellationToken);
        }
        catch (PermanentIngestionException ex)
        {
            logger.LogWarning(ex, "Permanent ingestion failure");
            await pipeline.MarkFailedAsync(payload, ex.Message, cancellationToken);
            await actions.DeadLetterMessageAsync(message, deadLetterReason: "PermanentFailure", deadLetterErrorDescription: ex.Message, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var lastAttempt = message.DeliveryCount >= options.Value.MaxDeliveryCount;
            logger.LogError(ex, "Transient ingestion failure (attempt {Attempt}/{Max})", message.DeliveryCount, options.Value.MaxDeliveryCount);

            if (lastAttempt)
            {
                await pipeline.MarkFailedAsync(payload, $"Failed after {message.DeliveryCount} attempts: {ex.GetType().Name}", cancellationToken);
            }

            // Abandon → Service Bus redelivers; after MaxDeliveryCount it moves the message to the DLQ itself.
            await actions.AbandonMessageAsync(message, cancellationToken: cancellationToken);
            throw;
        }
    }
}
