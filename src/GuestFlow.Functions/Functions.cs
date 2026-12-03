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

    /// <summary>A request's claim window has closed (Service Bus scheduled message).</summary>
    [Function("EscalationCheck")]
    public async Task EscalationCheck(
        [ServiceBusTrigger("escalation", Connection = "ServiceBus")] string requestId, CancellationToken ct)
    {
        if (Guid.TryParse(requestId, out var id))
            await sweeps.CheckEscalationAsync(id, ct);
    }

    /// <summary>
    /// Weekly, Sunday 03:00 Turkey time (UTC+3, no DST). Each run wakes the serverless database for at
    /// least its one-hour auto-pause delay, so maintenance runs as rarely as its jobs allow: retention is
    /// 30 days, and escalations and re-queues normally happen through messages, this is only the net.
    /// The previous per-minute timers kept the database awake around the clock.
    /// </summary>
    [Function("WeeklyMaintenance")]
    public async Task WeeklyMaintenance([TimerTrigger("0 0 0 * * 0")] TimerInfo timer, CancellationToken ct)
    {
        var anonymized = await sweeps.AnonymizeExpiredAsync(ct);
        var requeued = await triage.RequeueStuckAsync(TimeSpan.FromMinutes(10), ct);
        var escalated = await sweeps.EscalateOverdueAsync(ct);
        log.LogInformation("Weekly maintenance: anonymized {Anonymized}, re-queued {Requeued}, escalated {Escalated}", anonymized, requeued, escalated);
    }
}
