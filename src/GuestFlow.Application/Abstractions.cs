using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace GuestFlow.Application;

public interface IAppDbContext
{
    DbSet<Room> Rooms { get; }
    DbSet<GuestRequest> Requests { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Hands a new request to the triage worker. In Azure this is a Service Bus queue.</summary>
public interface ITriageQueue
{
    Task EnqueueAsync(Guid requestId, CancellationToken ct = default);
}

/// <summary>Decides department and priority and writes a Turkish summary. In Azure this calls an LLM.</summary>
public interface IRequestClassifier
{
    Task<TriageDecision> ClassifyAsync(string text, string language, CancellationToken ct = default);
}

public sealed record TriageDecision(Department Department, Priority Priority, string SummaryTr);

/// <summary>Guest photos. In Azure this is Blob Storage.</summary>
public interface IPhotoStore
{
    Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct = default);
    Task DeleteAsync(string blobName, CancellationToken ct = default);
}

/// <summary>
/// Asks for an escalation check of one request at a given time. In Azure this is a Service Bus
/// scheduled message, so nothing polls the database while the hotel is quiet.
/// </summary>
public interface IEscalationScheduler
{
    Task ScheduleAsync(Guid requestId, DateTimeOffset at, CancellationToken ct = default);
}
