using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuestFlow.Application;

public sealed record RetentionOptions
{
    public const string Section = "Retention";

    /// <summary>How long a resolved request keeps guest-identifying data.</summary>
    public TimeSpan KeepPersonalDataFor { get; init; } = TimeSpan.FromDays(30);
}

/// <summary>Periodic jobs. In Azure each runs as a timer-triggered function.</summary>
public sealed class SweepService(
    IAppDbContext db, IPhotoStore photos, SlaPolicy sla, RetentionOptions retention, TimeProvider clock,
    ILogger<SweepService> log)
{
    public async Task<int> EscalateOverdueAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var waiting = await db.Requests.Where(r => r.Status == RequestStatus.Triaged).ToListAsync(ct);

        var escalated = waiting.Where(r => r.TryEscalate(sla, now)).ToList();
        if (escalated.Count == 0)
            return 0;

        await db.SaveChangesAsync(ct);
        foreach (var r in escalated)
            log.LogWarning("Request {RequestId} room {Room} escalated to level {Level}", r.Id, r.RoomNumber, r.EscalationLevel);
        return escalated.Count;
    }

    public async Task<int> AnonymizeExpiredAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var cutoff = now - retention.KeepPersonalDataFor;

        var candidates = await db.Requests
            .Where(r => r.Status == RequestStatus.Resolved && r.AnonymizedAtUtc == null)
            .ToListAsync(ct);
        var expired = candidates.Where(r => r.ResolvedAtUtc < cutoff).ToList();
        if (expired.Count == 0)
            return 0;

        var blobs = expired.Select(r => r.Anonymize(now)).OfType<string>().ToList();
        await db.SaveChangesAsync(ct);

        // Rows first, blobs second: a failed blob delete leaves an orphan file (found by a storage
        // lifecycle rule), never a row that still points at a deleted photo.
        foreach (var blob in blobs)
        {
            try { await photos.DeleteAsync(blob, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Could not delete photo {Blob}", blob);
            }
        }
        return expired.Count;
    }
}
