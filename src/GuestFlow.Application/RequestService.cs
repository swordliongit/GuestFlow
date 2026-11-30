using GuestFlow.Domain;
using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace GuestFlow.Application;

public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Raised when two staff act on the same request at once and this one lost.</summary>
public sealed class ConflictException(string message) : Exception(message);

public sealed record SubmitRequest(string RoomToken, string Language, string Text, string? GuestName);

public sealed record PhotoUpload(Stream Content, string ContentType, long Length);

public sealed record BoardItem(
    Guid Id, string RoomNumber, string Language, string? SummaryTr, string Text,
    Department? Department, Priority? Priority, RequestStatus Status,
    DateTimeOffset ReceivedAtUtc, string? ClaimedBy, int EscalationLevel, bool TriagedByFallback);

public sealed class RequestService(IAppDbContext db, ITriageQueue queue, IPhotoStore photos, TimeProvider clock)
{
    public const long MaxPhotoBytes = 5 * 1024 * 1024;
    private static readonly string[] AllowedPhotoTypes = ["image/jpeg", "image/png", "image/webp"];

    public async Task<Room> GetRoomByTokenAsync(string token, CancellationToken ct = default) =>
        await db.Rooms.AsNoTracking().SingleOrDefaultAsync(r => r.QrToken == token, ct)
        ?? throw new NotFoundException("Bu QR kodu geçerli değil. Lütfen resepsiyona başvurun.");

    public async Task<Guid> SubmitAsync(SubmitRequest input, PhotoUpload? photo, CancellationToken ct = default)
    {
        var room = await GetRoomByTokenAsync(input.RoomToken, ct);

        string? blob = null;
        if (photo is not null)
        {
            if (photo.Length > MaxPhotoBytes)
                throw new DomainException("Fotoğraf en fazla 5 MB olabilir.");
            if (!AllowedPhotoTypes.Contains(photo.ContentType))
                throw new DomainException("Yalnızca JPEG, PNG veya WebP fotoğraf yüklenebilir.");
            blob = await photos.SaveAsync(photo.Content, photo.ContentType, ct);
        }

        var request = GuestRequest.Submit(room, input.Language, input.Text, input.GuestName, blob, clock.GetUtcNow());
        db.Requests.Add(request);
        await db.SaveChangesAsync(ct);

        // Saved first, queued second: if queueing fails the request is still on the board as "Received",
        // and TriageService.RequeueStuckAsync picks it up. The reverse order could lose a request entirely.
        await queue.EnqueueAsync(request.Id, ct);
        return request.Id;
    }

    public async Task<IReadOnlyList<BoardItem>> GetBoardAsync(Department? department, CancellationToken ct = default)
    {
        var query = db.Requests.AsNoTracking().Where(r => r.Status != RequestStatus.Resolved);
        if (department is not null)
            query = query.Where(r => r.Department == department);

        var items = await query
            .Select(r => new BoardItem(
                r.Id, r.RoomNumber, r.Language, r.SummaryTr, r.Text, r.Department, r.Priority, r.Status,
                r.ReceivedAtUtc, r.ClaimedBy, r.EscalationLevel, r.TriagedByFallback))
            .ToListAsync(ct);

        // Most urgent first, then oldest first. Sorted in memory: the open set is small and
        // SQLite (tests) cannot order by DateTimeOffset.
        return items
            .OrderByDescending(i => i.EscalationLevel)
            .ThenByDescending(i => i.Priority ?? Priority.Normal)
            .ThenBy(i => i.ReceivedAtUtc)
            .ToList();
    }

    public Task ClaimAsync(Guid id, string staff, CancellationToken ct = default) =>
        MutateAsync(id, r => r.Claim(staff, clock.GetUtcNow()), ct);

    public Task ResolveAsync(Guid id, string staff, CancellationToken ct = default) =>
        MutateAsync(id, r => r.Resolve(staff, clock.GetUtcNow()), ct);

    private async Task MutateAsync(Guid id, Action<GuestRequest> change, CancellationToken ct)
    {
        var request = await db.Requests.SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotFoundException("Talep bulunamadı.");
        change(request);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Bu talep az önce başka biri tarafından güncellendi. Pano yenileniyor.");
        }
    }
}
