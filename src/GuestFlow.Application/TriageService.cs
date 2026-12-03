using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuestFlow.Application;

public sealed class TriageService(
    IAppDbContext db, IRequestClassifier classifier, ITriageQueue queue, IEscalationScheduler escalations,
    SlaPolicy sla, TimeProvider clock, ILogger<TriageService> log)
{
    /// <summary>
    /// Processes one queue message. Safe to run twice for the same id (at-least-once delivery).
    /// A classifier failure never leaves a guest waiting: the request is routed to the front office
    /// with the original text, and flagged so the board shows it was not triaged automatically.
    /// </summary>
    public async Task ProcessAsync(Guid requestId, CancellationToken ct = default)
    {
        var request = await db.Requests.SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            log.LogWarning("Triage message for unknown request {RequestId} ignored", requestId);
            return;
        }
        if (request.Status != RequestStatus.Received)
            return; // duplicate delivery

        TriageDecision decision;
        var fallback = false;
        try
        {
            decision = await classifier.ClassifyAsync(request.Text, request.Language, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Classifier failed for request {RequestId}; routing to front office", requestId);
            decision = new TriageDecision(Department.FrontOffice, Priority.Normal, Truncate(request.Text));
            fallback = true;
        }

        if (request.ApplyTriage(decision.Department, decision.Priority, decision.SummaryTr, fallback, clock.GetUtcNow()))
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another delivery of the same message won the race; its result stands.
                log.LogInformation("Request {RequestId} was triaged concurrently", requestId);
                return;
            }

            // One check when the claim window closes, instead of a sweep that polls every minute.
            var due = request.TriagedAtUtc!.Value + sla.ClaimWithin(request.Priority!.Value);
            try
            {
                await escalations.ScheduleAsync(request.Id, due, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The nightly sweep escalates anything overdue, so a lost schedule is late, not lost.
                log.LogError(ex, "Could not schedule escalation check for {RequestId}", requestId);
            }
        }
    }

    /// <summary>Re-queues requests stuck in Received, e.g. when the queue was unreachable at submit time.</summary>
    public async Task<int> RequeueStuckAsync(TimeSpan olderThan, CancellationToken ct = default)
    {
        var cutoff = clock.GetUtcNow() - olderThan;
        var stuck = await db.Requests.AsNoTracking()
            .Where(r => r.Status == RequestStatus.Received)
            .Select(r => new { r.Id, r.ReceivedAtUtc })
            .ToListAsync(ct);

        var ids = stuck.Where(r => r.ReceivedAtUtc < cutoff).Select(r => r.Id).ToList();
        foreach (var id in ids)
            await queue.EnqueueAsync(id, ct);
        return ids.Count;
    }

    private static string Truncate(string text) =>
        text.Length <= GuestRequest.MaxSummaryLength ? text : text[..GuestRequest.MaxSummaryLength];
}
