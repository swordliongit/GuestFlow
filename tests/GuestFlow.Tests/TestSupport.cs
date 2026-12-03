using GuestFlow.Application;
using GuestFlow.Domain.Requests;
using GuestFlow.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GuestFlow.Tests;

/// <summary>
/// A real relational database (SQLite in memory) rather than the EF in-memory provider, so concurrency
/// tokens, unique indexes and foreign keys behave as they will in production.
/// </summary>
public sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public TestDb()
    {
        _connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();
    }

    /// <summary>Each call is a separate unit of work, like a separate HTTP request or function invocation.</summary>
    public AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    public Room AddRoom(string number = "101")
    {
        using var db = NewContext();
        var room = Room.Create(number);
        db.Rooms.Add(room);
        db.SaveChanges();
        return room;
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class FakeQueue : ITriageQueue
{
    public List<Guid> Sent { get; } = [];
    public bool Fail { get; set; }

    public Task EnqueueAsync(Guid requestId, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("queue down");
        Sent.Add(requestId);
        return Task.CompletedTask;
    }
}

public sealed class FakePhotos : IPhotoStore
{
    public List<string> Saved { get; } = [];
    public List<string> Deleted { get; } = [];

    public Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct = default)
    {
        var name = $"p{Saved.Count}.jpg";
        Saved.Add(name);
        return Task.FromResult(name);
    }

    public Task DeleteAsync(string blobName, CancellationToken ct = default)
    {
        Deleted.Add(blobName);
        return Task.CompletedTask;
    }
}

public sealed class FakeClassifier : IRequestClassifier
{
    public TriageDecision Decision { get; set; } = new(Department.Housekeeping, Priority.Low, "Havlu istiyor");
    public bool Fail { get; set; }
    public int Calls { get; private set; }

    public Task<TriageDecision> ClassifyAsync(string text, string language, CancellationToken ct = default)
    {
        Calls++;
        if (Fail) throw new HttpRequestException("model unavailable");
        return Task.FromResult(Decision);
    }
}

public sealed class FakeScheduler : IEscalationScheduler
{
    public List<(Guid Id, DateTimeOffset At)> Scheduled { get; } = [];

    public Task ScheduleAsync(Guid requestId, DateTimeOffset at, CancellationToken ct = default)
    {
        Scheduled.Add((requestId, at));
        return Task.CompletedTask;
    }
}

public static class Services
{
    public static readonly DateTimeOffset T0 = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);

    public static FakeTimeProvider Clock() => new(T0);

    public static RequestService Requests(AppDbContext db, FakeQueue q, FakePhotos p, TimeProvider clock) =>
        new(db, q, p, clock);

    public static TriageService Triage(AppDbContext db, IRequestClassifier c, ITriageQueue q, TimeProvider clock, IEscalationScheduler? s = null) =>
        new(db, c, q, s ?? new FakeScheduler(), SlaPolicy.Default, clock, NullLogger<TriageService>.Instance);

    public static SweepService Sweeps(AppDbContext db, IPhotoStore p, TimeProvider clock, RetentionOptions? r = null, IEscalationScheduler? s = null) =>
        new(db, p, s ?? new FakeScheduler(), SlaPolicy.Default, r ?? new RetentionOptions(), clock, NullLogger<SweepService>.Instance);
}
