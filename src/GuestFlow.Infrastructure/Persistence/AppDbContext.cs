using GuestFlow.Application;
using GuestFlow.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GuestFlow.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<GuestRequest> Requests => Set<GuestRequest>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Room>(Configure);
        b.Entity<GuestRequest>(Configure);
    }

    private static void Configure(EntityTypeBuilder<Room> e)
    {
        e.HasKey(r => r.Id);
        e.Property(r => r.Number).HasMaxLength(16).IsRequired();
        e.Property(r => r.QrToken).HasMaxLength(Room.TokenLength).IsUnicode(false).IsRequired();
        e.HasIndex(r => r.Number).IsUnique();
        e.HasIndex(r => r.QrToken).IsUnique();
    }

    private static void Configure(EntityTypeBuilder<GuestRequest> e)
    {
        e.ToTable("Requests");
        e.HasKey(r => r.Id);
        e.Property(r => r.Version).IsConcurrencyToken();

        e.Property(r => r.RoomNumber).HasMaxLength(16).IsRequired();
        e.Property(r => r.Language).HasMaxLength(2).IsUnicode(false).IsRequired();
        e.Property(r => r.Text).HasMaxLength(GuestRequest.MaxTextLength).IsRequired();
        e.Property(r => r.GuestName).HasMaxLength(100);
        e.Property(r => r.PhotoBlobName).HasMaxLength(100).IsUnicode(false);
        e.Property(r => r.SummaryTr).HasMaxLength(GuestRequest.MaxSummaryLength);
        e.Property(r => r.ClaimedBy).HasMaxLength(100);
        e.Property(r => r.ResolvedBy).HasMaxLength(100);

        // Stored as text so the database stays readable in ad-hoc queries and reports.
        e.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        e.Property(r => r.Department).HasConversion<string>().HasMaxLength(24).IsUnicode(false);
        e.Property(r => r.Priority).HasConversion<string>().HasMaxLength(16).IsUnicode(false);

        e.HasOne<Room>().WithMany().HasForeignKey(r => r.RoomId).OnDelete(DeleteBehavior.Restrict);

        // The board and every sweep filter by status first.
        e.HasIndex(r => new { r.Status, r.Department });
        e.HasIndex(r => new { r.Status, r.ResolvedAtUtc });
    }
}
