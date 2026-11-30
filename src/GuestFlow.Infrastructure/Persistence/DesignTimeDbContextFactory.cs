using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GuestFlow.Infrastructure.Persistence;

/// <summary>Lets `dotnet ef` build SQL Server migrations without starting the web host.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("GUESTFLOW_SQL")
            ?? "Server=localhost,1433;Database=guestflow;User Id=sa;Password=Local-Dev-Only-1;TrustServerCertificate=True";
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connection).Options);
    }
}
