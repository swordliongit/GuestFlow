using GuestFlow.Domain.Requests;
using GuestFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GuestFlow.Web;

public static class Seed
{
    /// <summary>
    /// Sqlite (local): build the schema from the model. SqlServer: apply migrations if enabled.
    /// Then make sure a few demo rooms exist so the QR flow can be tried immediately.
    /// </summary>
    public static async Task RunAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsSqlite())
        {
            Directory.CreateDirectory(Path.Combine(app.Environment.ContentRootPath, "App_Data"));
            await db.Database.EnsureCreatedAsync();
        }
        else if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            await db.Database.MigrateAsync();
        }

        var demoRooms = app.Configuration.GetSection("Demo:Rooms").Get<string[]>() ?? [];
        var existing = await db.Rooms.Select(r => r.Number).ToListAsync();
        foreach (var number in demoRooms.Except(existing))
            db.Rooms.Add(Room.Create(number));
        await db.SaveChangesAsync();
    }
}
