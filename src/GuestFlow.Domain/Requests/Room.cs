using System.Security.Cryptography;

namespace GuestFlow.Domain.Requests;

/// <summary>
/// A room and the token printed in its QR code. The token, not the room number, identifies the room
/// on the guest page, so nobody can raise requests for other rooms by guessing numbers.
/// </summary>
public sealed class Room
{
    public const int TokenLength = 22;

    public Guid Id { get; private set; }
    public string Number { get; private set; } = default!;
    public string QrToken { get; private set; } = default!;

    private Room() { } // EF Core

    public static Room Create(string number)
    {
        number = (number ?? string.Empty).Trim();
        if (number.Length is 0 or > 16)
            throw new DomainException("Oda numarası 1-16 karakter olmalı.");

        return new Room { Id = Guid.NewGuid(), Number = number, QrToken = NewToken() };
    }

    /// <summary>Invalidates printed QR codes, e.g. after a code was shared outside the room.</summary>
    public void RotateToken() => QrToken = NewToken();

    // 16 random bytes → 22 URL-safe characters (128 bits of entropy).
    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
