using GuestFlow.Application;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace GuestFlow.Functions;

public sealed class Functions(TriageService triage, SweepService sweeps, ILogger<Functions> log)
{
    /// <summary>
    /// One message per new request. If this throws, Service Bus redelivers; after MaxDeliveryCount
    /// the message goes to the dead-letter queue and the re-queue sweep below is the safety net.
    /// </summary>
    [Function("Triage")]
    public async Task Triage(
        [ServiceBusTrigger("triage", Connection = "ServiceBus")] string requestId, CancellationToken ct)
    {
        if (!Guid.TryParse(requestId, out var id))
        {
            log.LogError("Malformed triage message {Body}", requestId);
            return; // nothing to retry
        }
        await triage.ProcessAsync(id, ct);
    }

    [Function("EscalateOverdue")]
    public async Task EscalateOverdue([TimerTrigger("0 */1 * * * *")] TimerInfo timer, CancellationToken ct)
    {
        var n = await sweeps.EscalateOverdueAsync(ct);
        if (n > 0) log.LogInformation("Escalated {Count} requests", n);
    }

    [Function("RequeueStuck")]
    public async Task RequeueStuck([TimerTrigger("0 */5 * * * *")] TimerInfo timer, CancellationToken ct)
    {
        var n = await triage.RequeueStuckAsync(TimeSpan.FromMinutes(5), ct);
        if (n > 0) log.LogWarning("Re-queued {Count} requests stuck in Received", n);
    }

    /// <summary>Nightly, 03:00 Turkey time (UTC+3, no DST).</summary>
    [Function("AnonymizeExpired")]
    public async Task AnonymizeExpired([TimerTrigger("0 0 0 * * *")] TimerInfo timer, CancellationToken ct)
    {
        var n = await sweeps.AnonymizeExpiredAsync(ct);
        log.LogInformation("Anonymized {Count} requests past retention", n);
    }
}
