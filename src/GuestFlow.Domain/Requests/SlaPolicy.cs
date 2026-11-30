namespace GuestFlow.Domain.Requests;

/// <summary>How long a triaged request may wait for someone to claim it, by priority.</summary>
public sealed record SlaPolicy(TimeSpan Urgent, TimeSpan High, TimeSpan Normal, TimeSpan Low)
{
    public static SlaPolicy Default { get; } = new(
        Urgent: TimeSpan.FromMinutes(5),
        High: TimeSpan.FromMinutes(15),
        Normal: TimeSpan.FromMinutes(30),
        Low: TimeSpan.FromHours(2));

    public TimeSpan ClaimWithin(Priority priority) => priority switch
    {
        Priority.Urgent => Urgent,
        Priority.High => High,
        Priority.Normal => Normal,
        Priority.Low => Low,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, null),
    };
}
