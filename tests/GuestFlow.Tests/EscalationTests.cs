using GuestFlow.Application;
using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using static GuestFlow.Tests.Services;

namespace GuestFlow.Tests;

/// <summary>Escalation is event-driven: triage books one check per claim window; nothing polls.</summary>
public class EscalationTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly FakeQueue _queue = new();
    private readonly FakePhotos _photos = new();
    private readonly FakeScheduler _scheduler = new();
    private readonly FakeClassifier _classifier = new() { Decision = new(Department.Technical, Priority.High, "Klima") };
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();

    public void Dispose() => _db.Dispose();

    private async Task<Guid> SubmitAndTriageAsync()
    {
        var room = _db.AddRoom();
        Guid id;
        using (var ctx = _db.NewContext())
            id = await Requests(ctx, _queue, _photos, _clock).SubmitAsync(new SubmitRequest(room.QrToken, "en", "AC broken", null), null);
        using (var ctx = _db.NewContext())
            await Triage(ctx, _classifier, _queue, _clock, _scheduler).ProcessAsync(id);
        return id;
    }

    private async Task CheckAsync(Guid id)
    {
        using var ctx = _db.NewContext();
        await Sweeps(ctx, _photos, _clock, s: _scheduler).CheckEscalationAsync(id);
    }

    private GuestRequest Load(Guid id)
    {
        using var ctx = _db.NewContext();
        return ctx.Requests.AsNoTracking().Single(r => r.Id == id);
    }

    [Fact]
    public async Task Triage_books_a_check_when_the_claim_window_closes()
    {
        var id = await SubmitAndTriageAsync();
        Assert.Equal([(id, T0 + SlaPolicy.Default.High)], _scheduler.Scheduled);
    }

    [Fact]
    public async Task Unclaimed_request_is_escalated_and_the_next_check_is_booked()
    {
        var id = await SubmitAndTriageAsync();
        _clock.Advance(SlaPolicy.Default.High);
        await CheckAsync(id);

        Assert.Equal(1, Load(id).EscalationLevel);
        Assert.Equal((id, _clock.GetUtcNow() + SlaPolicy.Default.High), _scheduler.Scheduled[^1]);
    }

    [Fact]
    public async Task Chain_stops_at_the_top_level()
    {
        var id = await SubmitAndTriageAsync();
        for (var i = 0; i < 4; i++)
        {
            _clock.Advance(SlaPolicy.Default.High);
            await CheckAsync(id);
        }
        Assert.Equal(GuestRequest.MaxEscalationLevel, Load(id).EscalationLevel);
        Assert.Equal(GuestRequest.MaxEscalationLevel, _scheduler.Scheduled.Count); // the triage booking + one after each escalation below the top
    }

    [Fact]
    public async Task Claimed_request_ends_the_chain()
    {
        var id = await SubmitAndTriageAsync();
        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ClaimAsync(id, "Ayşe");
        _clock.Advance(SlaPolicy.Default.High);
        await CheckAsync(id);

        Assert.Equal(0, Load(id).EscalationLevel);
        Assert.Single(_scheduler.Scheduled); // only the one triage booked
    }

    [Fact]
    public async Task Early_message_rebooks_instead_of_escalating()
    {
        var id = await SubmitAndTriageAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        await CheckAsync(id);

        Assert.Equal(0, Load(id).EscalationLevel);
        Assert.Equal((id, T0 + SlaPolicy.Default.High), _scheduler.Scheduled[^1]);
    }
}
