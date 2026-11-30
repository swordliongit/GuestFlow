using GuestFlow.Application;
using GuestFlow.Domain;
using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using static GuestFlow.Tests.Services;

namespace GuestFlow.Tests;

public class WorkflowTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly FakeQueue _queue = new();
    private readonly FakePhotos _photos = new();
    private readonly FakeClassifier _classifier = new();
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock();

    public void Dispose() => _db.Dispose();

    private async Task<Guid> SubmitAsync(Room room, string text = "Two more towels please", string? name = "Anna", bool photo = false)
    {
        using var ctx = _db.NewContext();
        var upload = photo ? new PhotoUpload(new MemoryStream([1, 2, 3]), "image/jpeg", 3) : null;
        return await Requests(ctx, _queue, _photos, _clock)
            .SubmitAsync(new SubmitRequest(room.QrToken, "en", text, name), upload);
    }

    private async Task TriageAsync(Guid id)
    {
        using var ctx = _db.NewContext();
        await Triage(ctx, _classifier, _queue, _clock).ProcessAsync(id);
    }

    private GuestRequest Load(Guid id)
    {
        using var ctx = _db.NewContext();
        return ctx.Requests.AsNoTracking().Single(r => r.Id == id);
    }

    [Fact]
    public async Task Submit_saves_then_queues_for_triage()
    {
        var room = _db.AddRoom();
        var id = await SubmitAsync(room, photo: true);

        Assert.Equal([id], _queue.Sent);
        var saved = Load(id);
        Assert.Equal(RequestStatus.Received, saved.Status);
        Assert.Equal("101", saved.RoomNumber);
        Assert.Equal("p0.jpg", saved.PhotoBlobName);
    }

    [Fact]
    public async Task Unknown_qr_token_is_rejected()
    {
        using var ctx = _db.NewContext();
        await Assert.ThrowsAsync<NotFoundException>(() => Requests(ctx, _queue, _photos, _clock)
            .SubmitAsync(new SubmitRequest("not-a-real-token", "en", "towels", null), null));
        Assert.Empty(_queue.Sent);
    }

    [Theory]
    [InlineData("application/pdf", 10)]
    [InlineData("image/jpeg", RequestService.MaxPhotoBytes + 1)]
    public async Task Bad_photos_are_rejected_before_anything_is_stored(string type, long length)
    {
        var room = _db.AddRoom();
        using var ctx = _db.NewContext();
        await Assert.ThrowsAsync<DomainException>(() => Requests(ctx, _queue, _photos, _clock)
            .SubmitAsync(new SubmitRequest(room.QrToken, "en", "broken", null), new PhotoUpload(Stream.Null, type, length)));
        Assert.Empty(_photos.Saved);
        Assert.Empty(ctx.Requests);
    }

    [Fact]
    public async Task Request_stays_on_board_when_queue_is_down_and_is_requeued_later()
    {
        var room = _db.AddRoom();
        _queue.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SubmitAsync(room));

        using (var ctx = _db.NewContext())
            Assert.Single(ctx.Requests); // saved before the queue was touched

        _queue.Fail = false;
        _clock.Advance(TimeSpan.FromMinutes(3));
        using (var ctx = _db.NewContext())
            Assert.Equal(1, await Triage(ctx, _classifier, _queue, _clock).RequeueStuckAsync(TimeSpan.FromMinutes(2)));
        Assert.Single(_queue.Sent);
    }

    [Fact]
    public async Task Triage_applies_classifier_decision()
    {
        var id = await SubmitAsync(_db.AddRoom());
        await TriageAsync(id);

        var r = Load(id);
        Assert.Equal(RequestStatus.Triaged, r.Status);
        Assert.Equal(Department.Housekeeping, r.Department);
        Assert.Equal("Havlu istiyor", r.SummaryTr);
        Assert.False(r.TriagedByFallback);
    }

    [Fact]
    public async Task Duplicate_delivery_does_not_call_the_model_twice()
    {
        var id = await SubmitAsync(_db.AddRoom());
        await TriageAsync(id);
        await TriageAsync(id);

        Assert.Equal(1, _classifier.Calls);
    }

    [Fact]
    public async Task Classifier_outage_routes_to_front_office_instead_of_losing_the_request()
    {
        _classifier.Fail = true;
        var id = await SubmitAsync(_db.AddRoom(), text: "Help, water everywhere");
        await TriageAsync(id);

        var r = Load(id);
        Assert.Equal(RequestStatus.Triaged, r.Status);
        Assert.Equal(Department.FrontOffice, r.Department);
        Assert.Equal("Help, water everywhere", r.SummaryTr);
        Assert.True(r.TriagedByFallback);
    }

    [Fact]
    public async Task Two_staff_claiming_at_once_one_wins_one_gets_a_conflict()
    {
        var id = await SubmitAsync(_db.AddRoom());
        await TriageAsync(id);

        using var ctxA = _db.NewContext();
        using var ctxB = _db.NewContext();
        // Both load the request before either saves: the race the concurrency token exists for.
        var a = await ctxA.Requests.SingleAsync(r => r.Id == id);
        var b = await ctxB.Requests.SingleAsync(r => r.Id == id);
        a.Claim("Ayşe", T0);
        b.Claim("Mehmet", T0);

        await ctxA.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctxB.SaveChangesAsync());
        Assert.Equal("Ayşe", Load(id).ClaimedBy);
    }

    [Fact]
    public async Task Service_turns_a_lost_race_into_a_conflict_message()
    {
        var id = await SubmitAsync(_db.AddRoom());
        await TriageAsync(id);

        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ClaimAsync(id, "Ayşe");

        using (var ctx = _db.NewContext())
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() => Requests(ctx, _queue, _photos, _clock).ClaimAsync(id, "Mehmet"));
            Assert.Contains("Ayşe", ex.Message);
        }
    }

    [Fact]
    public async Task Board_shows_open_requests_escalated_and_urgent_first()
    {
        var room = _db.AddRoom();
        var normal = await SubmitAsync(room, "towels");
        await TriageAsync(normal);

        _classifier.Decision = new(Department.Technical, Priority.Urgent, "Su basıyor");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var urgent = await SubmitAsync(room, "water everywhere");
        await TriageAsync(urgent);

        var done = await SubmitAsync(room, "done");
        await TriageAsync(done);
        using (var ctx = _db.NewContext())
        {
            var svc = Requests(ctx, _queue, _photos, _clock);
            await svc.ClaimAsync(done, "Ayşe");
        }
        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ResolveAsync(done, "Ayşe");

        using var read = _db.NewContext();
        var board = await Requests(read, _queue, _photos, _clock).GetBoardAsync(null);
        Assert.Equal([urgent, normal], board.Select(b => b.Id));

        var technical = await Requests(read, _queue, _photos, _clock).GetBoardAsync(Department.Technical);
        Assert.Equal([urgent], technical.Select(b => b.Id));
    }

    [Fact]
    public async Task Escalation_sweep_escalates_only_overdue_unclaimed_requests()
    {
        var room = _db.AddRoom();
        _classifier.Decision = new(Department.Technical, Priority.High, "Klima");
        var waiting = await SubmitAsync(room);
        await TriageAsync(waiting);
        var claimed = await SubmitAsync(room);
        await TriageAsync(claimed);
        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ClaimAsync(claimed, "Ayşe");

        _clock.Advance(TimeSpan.FromMinutes(16));
        using (var ctx = _db.NewContext())
            Assert.Equal(1, await Sweeps(ctx, _photos, _clock).EscalateOverdueAsync());

        Assert.Equal(1, Load(waiting).EscalationLevel);
        Assert.Equal(0, Load(claimed).EscalationLevel);
    }

    [Fact]
    public async Task Retention_sweep_anonymizes_old_resolved_requests_and_deletes_photos()
    {
        var room = _db.AddRoom();
        var old = await SubmitAsync(room, photo: true);
        await TriageAsync(old);
        var open = await SubmitAsync(room, photo: true);
        await TriageAsync(open);
        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ClaimAsync(old, "Ayşe");
        using (var ctx = _db.NewContext())
            await Requests(ctx, _queue, _photos, _clock).ResolveAsync(old, "Ayşe");

        _clock.Advance(TimeSpan.FromDays(31));
        using (var ctx = _db.NewContext())
            Assert.Equal(1, await Sweeps(ctx, _photos, _clock).AnonymizeExpiredAsync());

        var anonymized = Load(old);
        Assert.Equal(GuestRequest.AnonymizedText, anonymized.Text);
        Assert.Null(anonymized.GuestName);
        Assert.Equal(["p0.jpg"], _photos.Deleted);

        // An open request is never anonymized, however old: staff still need to read it.
        Assert.NotEqual(GuestRequest.AnonymizedText, Load(open).Text);
    }
}
