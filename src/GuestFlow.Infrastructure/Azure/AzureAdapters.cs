using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using GuestFlow.Application;
using GuestFlow.Infrastructure.Local;

namespace GuestFlow.Infrastructure.Azure;

public sealed class ServiceBusTriageQueue(ServiceBusSender sender) : ITriageQueue
{
    public const string QueueName = "triage";

    public Task EnqueueAsync(Guid requestId, CancellationToken ct = default) =>
        sender.SendMessageAsync(new ServiceBusMessage(requestId.ToString())
        {
            // Basic tier has no duplicate detection, so a request can be delivered twice
            // (e.g. the re-queue sweep racing a slow first delivery). TriageService is idempotent for that.
            MessageId = requestId.ToString(),
            ContentType = "text/plain",
        }, ct);
}

public sealed class ServiceBusEscalationScheduler(ServiceBusSender sender) : IEscalationScheduler
{
    public const string QueueName = "escalation";

    // A scheduled message stays in the queue, invisible, until `at`; then the function receives it.
    public Task ScheduleAsync(Guid requestId, DateTimeOffset at, CancellationToken ct = default) =>
        sender.ScheduleMessageAsync(new ServiceBusMessage(requestId.ToString()) { ContentType = "text/plain" }, at, ct);
}

public sealed class BlobPhotoStore(BlobContainerClient container) : IPhotoStore
{
    public const string ContainerName = "photos";

    public async Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct = default)
    {
        var name = $"{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}{LocalPhotoStore.Extension(contentType)}";
        await container.GetBlobClient(name).UploadAsync(content,
            new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } }, ct);
        return name;
    }

    public Task DeleteAsync(string blobName, CancellationToken ct = default) =>
        container.GetBlobClient(blobName).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
}
