namespace GuestFlow.Domain;

/// <summary>A business rule was violated. Messages are user-facing (Turkish) and safe to show.</summary>
public sealed class DomainException(string message) : Exception(message);
