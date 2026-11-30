namespace GuestFlow.Domain.Requests;

/// <summary>
/// A request a guest raises from their room. Lifecycle: Received → Triaged → Claimed → Resolved.
/// Every state change goes through a method that enforces the transition, so an invalid
/// state cannot be written from a controller, a function or a test by accident.
/// </summary>
public sealed class GuestRequest
{
    public const int MaxTextLength = 1000;
    public const int MaxSummaryLength = 300;
    public const int MaxEscalationLevel = 2;
    public const string AnonymizedText = "[anonimleştirildi]";

    public Guid Id { get; private set; }
    public Guid RoomId { get; private set; }
    public string RoomNumber { get; private set; } = default!;

    /// <summary>ISO 639-1 code of the language the guest wrote in (tr, en, de, ru…).</summary>
    public string Language { get; private set; } = default!;
    public string Text { get; private set; } = default!;
    public string? GuestName { get; private set; }
    public string? PhotoBlobName { get; private set; }
    public DateTimeOffset ReceivedAtUtc { get; private set; }

    public RequestStatus Status { get; private set; }

    public Department? Department { get; private set; }
    public Priority? Priority { get; private set; }

    /// <summary>Short Turkish summary for staff, whatever language the guest wrote in.</summary>
    public string? SummaryTr { get; private set; }
    public DateTimeOffset? TriagedAtUtc { get; private set; }

    /// <summary>True when automatic triage failed and the request was routed with safe defaults.</summary>
    public bool TriagedByFallback { get; private set; }

    public string? ClaimedBy { get; private set; }
    public DateTimeOffset? ClaimedAtUtc { get; private set; }
    public string? ResolvedBy { get; private set; }
    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    public int EscalationLevel { get; private set; }
    public DateTimeOffset? LastEscalatedAtUtc { get; private set; }

    public DateTimeOffset? AnonymizedAtUtc { get; private set; }

    /// <summary>
    /// Optimistic concurrency token, renewed on every change: two staff claiming the same request
    /// cannot both win. A Guid rather than SQL Server rowversion so the rule holds on every provider.
    /// </summary>
    public Guid Version { get; private set; }

    private GuestRequest() { } // EF Core

    public static GuestRequest Submit(
        Room room, string language, string text, string? guestName, string? photoBlobName, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(room);

        text = (text ?? string.Empty).Trim();
        if (text.Length == 0)
            throw new DomainException("Talep metni boş olamaz.");
        if (text.Length > MaxTextLength)
            throw new DomainException($"Talep metni en fazla {MaxTextLength} karakter olabilir.");

        language = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (language.Length != 2 || !language.All(char.IsAsciiLetterLower))
            throw new DomainException("Dil kodu iki harfli ISO kodu olmalı (ör. tr, en, de, ru).");

        guestName = string.IsNullOrWhiteSpace(guestName) ? null : guestName.Trim();
        if (guestName is { Length: > 100 })
            throw new DomainException("İsim en fazla 100 karakter olabilir.");

        return new GuestRequest
        {
            Id = Guid.NewGuid(),
            RoomId = room.Id,
            RoomNumber = room.Number,
            Language = language,
            Text = text,
            GuestName = guestName,
            PhotoBlobName = photoBlobName,
            ReceivedAtUtc = nowUtc,
            Status = RequestStatus.Received,
            Version = Guid.NewGuid(),
        };
    }

    /// <summary>
    /// Applies the routing decision. Idempotent for the at-least-once queue: a message delivered twice
    /// must not overwrite a request that staff are already working on.
    /// </summary>
    /// <returns>False when the request was already past triage and nothing changed.</returns>
    public bool ApplyTriage(Department department, Priority priority, string summaryTr, bool fallback, DateTimeOffset nowUtc)
    {
        if (Status != RequestStatus.Received)
            return false;

        summaryTr = (summaryTr ?? string.Empty).Trim();
        if (summaryTr.Length == 0)
            throw new DomainException("Triage özeti boş olamaz.");
        if (summaryTr.Length > MaxSummaryLength)
            summaryTr = summaryTr[..MaxSummaryLength];

        Department = department;
        Priority = priority;
        SummaryTr = summaryTr;
        TriagedByFallback = fallback;
        TriagedAtUtc = nowUtc;
        Status = RequestStatus.Triaged;
        Version = Guid.NewGuid();
        return true;
    }

    public void Claim(string staff, DateTimeOffset nowUtc)
    {
        staff = RequireStaff(staff);
        if (Status != RequestStatus.Triaged)
            throw new DomainException(Status switch
            {
                RequestStatus.Received => "Talep henüz yönlendirilmedi.",
                RequestStatus.Claimed => $"Talebi {ClaimedBy} zaten üstlendi.",
                _ => "Talep kapanmış.",
            });

        ClaimedBy = staff;
        ClaimedAtUtc = nowUtc;
        Status = RequestStatus.Claimed;
        Version = Guid.NewGuid();
    }

    public void Resolve(string staff, DateTimeOffset nowUtc)
    {
        staff = RequireStaff(staff);
        if (Status != RequestStatus.Claimed)
            throw new DomainException("Yalnızca üstlenilmiş bir talep kapatılabilir.");

        ResolvedBy = staff;
        ResolvedAtUtc = nowUtc;
        Status = RequestStatus.Resolved;
        Version = Guid.NewGuid();
    }

    /// <summary>
    /// A triaged request nobody has claimed within its SLA is escalated one level; it is escalated again
    /// only after another full SLA window passes, so supervisors are not paged on every sweep.
    /// </summary>
    public bool TryEscalate(SlaPolicy sla, DateTimeOffset nowUtc)
    {
        if (Status != RequestStatus.Triaged || Priority is null || TriagedAtUtc is null)
            return false;
        if (EscalationLevel >= MaxEscalationLevel)
            return false;

        var window = sla.ClaimWithin(Priority.Value);
        var since = LastEscalatedAtUtc ?? TriagedAtUtc.Value;
        if (nowUtc - since < window)
            return false;

        EscalationLevel++;
        LastEscalatedAtUtc = nowUtc;
        Version = Guid.NewGuid();
        return true;
    }

    /// <summary>
    /// KVKK/GDPR retention: once a request is closed long enough, everything that could identify the guest
    /// is removed. The operational facts (room, department, timings) stay for reporting.
    /// </summary>
    /// <returns>The photo blob to delete, if any.</returns>
    public string? Anonymize(DateTimeOffset nowUtc)
    {
        if (AnonymizedAtUtc is not null)
            return null;

        var photo = PhotoBlobName;
        Text = AnonymizedText;
        GuestName = null;
        PhotoBlobName = null;
        SummaryTr = SummaryTr is null ? null : AnonymizedText;
        AnonymizedAtUtc = nowUtc;
        Version = Guid.NewGuid();
        return photo;
    }

    private static string RequireStaff(string staff)
    {
        staff = (staff ?? string.Empty).Trim();
        if (staff.Length == 0)
            throw new DomainException("Personel adı gerekli.");
        if (staff.Length > 100)
            throw new DomainException("Personel adı en fazla 100 karakter olabilir.");
        return staff;
    }
}
