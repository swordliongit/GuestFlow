using GuestFlow.Domain;
using GuestFlow.Domain.Requests;

namespace GuestFlow.Tests;

public class DomainTests
{
    private static readonly DateTimeOffset T0 = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Room Room101 = Room.Create("101");

    private static GuestRequest Triaged(Priority priority = Priority.Normal)
    {
        var r = GuestRequest.Submit(Room101, "en", "The air conditioning is not working", "Anna", "a.jpg", T0);
        r.ApplyTriage(Department.Technical, priority, "Klima çalışmıyor", fallback: false, T0);
        return r;
    }

    [Fact]
    public void Submit_normalizes_input_and_starts_received()
    {
        var r = GuestRequest.Submit(Room101, " DE ", "  Handtücher bitte  ", " ", null, T0);

        Assert.Equal(RequestStatus.Received, r.Status);
        Assert.Equal("de", r.Language);
        Assert.Equal("Handtücher bitte", r.Text);
        Assert.Null(r.GuestName);
        Assert.Equal("101", r.RoomNumber);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Submit_rejects_empty_text(string text) =>
        Assert.Throws<DomainException>(() => GuestRequest.Submit(Room101, "tr", text, null, null, T0));

    [Theory]
    [InlineData("t")]
    [InlineData("tur")]
    [InlineData("1r")]
    public void Submit_rejects_bad_language_codes(string lang) =>
        Assert.Throws<DomainException>(() => GuestRequest.Submit(Room101, lang, "Havlu", null, null, T0));

    [Fact]
    public void Submit_rejects_text_over_limit() =>
        Assert.Throws<DomainException>(() =>
            GuestRequest.Submit(Room101, "tr", new string('a', GuestRequest.MaxTextLength + 1), null, null, T0));

    [Fact]
    public void Triage_is_idempotent_once_staff_have_the_request()
    {
        var r = Triaged();
        r.Claim("Ahmet", T0.AddMinutes(1));

        var changed = r.ApplyTriage(Department.Housekeeping, Priority.Low, "başka", fallback: false, T0.AddMinutes(2));

        Assert.False(changed);
        Assert.Equal(Department.Technical, r.Department);
        Assert.Equal(RequestStatus.Claimed, r.Status);
    }

    [Fact]
    public void Every_change_renews_the_concurrency_version()
    {
        var r = GuestRequest.Submit(Room101, "tr", "Havlu", null, null, T0);
        var v0 = r.Version;
        r.ApplyTriage(Department.Housekeeping, Priority.Low, "Havlu", false, T0);
        var v1 = r.Version;
        r.Claim("Ayşe", T0);

        Assert.NotEqual(v0, v1);
        Assert.NotEqual(v1, r.Version);
    }

    [Fact]
    public void Claim_requires_triage_and_cannot_be_taken_twice()
    {
        var received = GuestRequest.Submit(Room101, "tr", "Havlu", null, null, T0);
        Assert.Throws<DomainException>(() => received.Claim("Ayşe", T0));

        var r = Triaged();
        r.Claim("Ayşe", T0);
        var ex = Assert.Throws<DomainException>(() => r.Claim("Mehmet", T0));
        Assert.Contains("Ayşe", ex.Message);
    }

    [Fact]
    public void Resolve_requires_claim()
    {
        var r = Triaged();
        Assert.Throws<DomainException>(() => r.Resolve("Ayşe", T0));

        r.Claim("Ayşe", T0);
        r.Resolve("Ayşe", T0.AddMinutes(10));
        Assert.Equal(RequestStatus.Resolved, r.Status);
        Assert.Equal(T0.AddMinutes(10), r.ResolvedAtUtc);
    }

    [Fact]
    public void Escalation_waits_a_full_sla_window_between_levels_and_stops_at_max()
    {
        var sla = SlaPolicy.Default; // High = 15 min
        var r = Triaged(Priority.High);

        Assert.False(r.TryEscalate(sla, T0.AddMinutes(14)));
        Assert.True(r.TryEscalate(sla, T0.AddMinutes(15)));
        Assert.False(r.TryEscalate(sla, T0.AddMinutes(20)));   // only 5 min since last escalation
        Assert.True(r.TryEscalate(sla, T0.AddMinutes(30)));
        Assert.False(r.TryEscalate(sla, T0.AddHours(5)));      // capped
        Assert.Equal(GuestRequest.MaxEscalationLevel, r.EscalationLevel);
    }

    [Fact]
    public void Claimed_requests_are_never_escalated()
    {
        var r = Triaged(Priority.Urgent);
        r.Claim("Ayşe", T0.AddMinutes(1));
        Assert.False(r.TryEscalate(SlaPolicy.Default, T0.AddHours(1)));
    }

    [Fact]
    public void Anonymize_removes_personal_data_keeps_operational_facts_and_runs_once()
    {
        var r = Triaged();
        r.Claim("Ayşe", T0);
        r.Resolve("Ayşe", T0);

        var photo = r.Anonymize(T0.AddDays(31));

        Assert.Equal("a.jpg", photo);
        Assert.Equal(GuestRequest.AnonymizedText, r.Text);
        Assert.Equal(GuestRequest.AnonymizedText, r.SummaryTr);
        Assert.Null(r.GuestName);
        Assert.Null(r.PhotoBlobName);
        Assert.Equal("101", r.RoomNumber);
        Assert.Equal(Department.Technical, r.Department);
        Assert.Null(r.Anonymize(T0.AddDays(32)));
    }

    [Fact]
    public void Room_tokens_are_unguessable_and_rotate()
    {
        var a = Room.Create("101");
        var b = Room.Create("101");
        var before = a.QrToken;
        a.RotateToken();

        Assert.Equal(Room.TokenLength, before.Length);
        Assert.NotEqual(before, a.QrToken);
        Assert.NotEqual(a.QrToken, b.QrToken);
        Assert.DoesNotContain('/', a.QrToken);
        Assert.DoesNotContain('+', a.QrToken);
    }
}
