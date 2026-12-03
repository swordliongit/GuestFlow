using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GuestFlow.Application;
using GuestFlow.Domain;
using GuestFlow.Domain.Requests;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;

namespace GuestFlow.Web;

public static class Endpoints
{
    public const string GuestSubmitPolicy = "guest-submit";

    public static void MapGuestFlow(this WebApplication app)
    {
        // Guest form posts here (multipart, works without JavaScript on any phone), then redirects back.
        app.MapPost("/r/{token}", async (
            string token, [FromForm] string language, [FromForm] string text, [FromForm] string? guestName,
            IFormFile? photo, RequestService requests, CancellationToken ct) =>
        {
            await using var stream = photo?.OpenReadStream();
            var upload = photo is null || photo.Length == 0 ? null : new PhotoUpload(stream!, photo.ContentType, photo.Length);
            await requests.SubmitAsync(new SubmitRequest(token, language, text, guestName), upload, ct);
            return Results.Redirect($"/r/{Uri.EscapeDataString(token)}?lang={Uri.EscapeDataString(language)}&sent=1");
        }).RequireRateLimiting(GuestSubmitPolicy);

        var staff = app.MapGroup("/api").RequireAuthorization();
        staff.MapGet("/board", (Department? department, RequestService requests, CancellationToken ct) =>
            requests.GetBoardAsync(department, ct));
        staff.MapPost("/requests/{id:guid}/claim", async (Guid id, ClaimsPrincipal user, RequestService requests, CancellationToken ct) =>
        {
            await requests.ClaimAsync(id, user.Identity!.Name!, ct);
            return Results.NoContent();
        });
        staff.MapPost("/requests/{id:guid}/resolve", async (Guid id, ClaimsPrincipal user, RequestService requests, CancellationToken ct) =>
        {
            await requests.ResolveAsync(id, user.Identity!.Name!, ct);
            return Results.NoContent();
        });

        // Staff sign-in: one shared access key per hotel (kept in Key Vault in Azure) plus the person's name,
        // which is what appears as "claimed by". A real rollout would use Entra ID; see docs/decisions.
        app.MapPost("/staff/login", async (
            [FromForm] string name, [FromForm] string accessKey, [FromForm] string? returnUrl,
            HttpContext http, IConfiguration config) =>
        {
            var expected = config["Staff:AccessKey"] ?? throw new InvalidOperationException("Staff:AccessKey is not configured.");
            name = name.Trim();
            if (name.Length is 0 or > 100 || !FixedTimeEquals(accessKey, expected))
                return Results.Redirect("/staff/login?error=1");

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.LocalRedirect(string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith('/') ? "/board" : returnUrl);
        });

        app.MapPost("/staff/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/staff/login");
        });

        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>Maps business errors to problem details; anything else stays a 500 with no internals leaked.</summary>
    public static async ValueTask<bool> TryWriteProblemAsync(HttpContext http, Exception ex)
    {
        var (status, title) = ex switch
        {
            DomainException => (StatusCodes.Status400BadRequest, ex.Message),
            NotFoundException => (StatusCodes.Status404NotFound, ex.Message),
            ConflictException => (StatusCodes.Status409Conflict, ex.Message),
            _ => (0, string.Empty),
        };
        if (status == 0)
            return false;

        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(new ProblemDetails { Status = status, Title = title });
        return true;
    }
}

public sealed class ProblemHandler : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct) =>
        Endpoints.TryWriteProblemAsync(http, ex);
}
