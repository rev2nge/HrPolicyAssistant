using Azure.Messaging.ServiceBus;
using HrPolicyAssistant.Core.Ingestion;

namespace HrPolicyAssistant.Infrastructure.Messaging;

public sealed class IngestionPublisher(ServiceBusSender sender)
{
    public Task PublishAsync(IngestionMessage message, CancellationToken cancellationToken)
    {
        var sbMessage = new ServiceBusMessage(BinaryData.FromObjectAsJson(message))
        {
            ContentType = "application/json",
            Subject = "policy-document.uploaded",
            // Basic tier has no duplicate detection; the consumer is idempotent instead (deterministic chunk keys).
            MessageId = $"{message.DocumentId:N}-{message.ContentSha256[..12]}",
        };

        return sender.SendMessageAsync(sbMessage, cancellationToken);
    }
}
