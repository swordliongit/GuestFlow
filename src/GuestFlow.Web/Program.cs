using System.Threading.RateLimiting;
using GuestFlow.Application;
using GuestFlow.Infrastructure;
using GuestFlow.Infrastructure.Persistence;
using GuestFlow.Web;
using GuestFlow.Web.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemHandler>();
// /health is liveness only: App Service pings it every minute, and a database check there would keep
// the serverless database awake around the clock. /health/ready includes the database.
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>(tags: ["ready"]);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/staff/login";
        o.Cookie.Name = "guestflow.staff";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(12); // one shift
        o.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();

// A printed QR code is public; this keeps one room (or a script) from flooding the board.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(Endpoints.GuestSubmitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Request.RouteValues["token"]?.ToString() ?? "none",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }));
});

var retention = builder.Configuration.GetSection(RetentionOptions.Section).Get<RetentionOptions>() ?? new RetentionOptions();
builder.Services.AddApplication(retention);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddClassifier(builder.Configuration);
builder.Services.AddQueueAndStorage(builder.Configuration, Path.Combine(builder.Environment.ContentRootPath, "App_Data", "photos"));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler();
    app.UseHsts();
}
else
{
    app.UseExceptionHandler();
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapGuestFlow();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await Seed.RunAsync(app);
app.Run();

public partial class Program;
