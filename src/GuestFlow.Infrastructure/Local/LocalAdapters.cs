using System.Threading.Channels;
using GuestFlow.Application;
using GuestFlow.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GuestFlow.Infrastructure.Local;

// Stand-ins for the Azure services so the whole flow runs on a laptop with no cloud account.
// Each one implements the same interface as its Azure counterpart; nothing above Infrastructure knows which is wired.

/// <summary>In-process queue; a hosted service plays the role of the Service Bus-triggered function.</summary>
public sealed class InProcessTriageQueue : ITriageQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();
    public ChannelReader<Guid> Reader => _channel.Reader;

    public Task EnqueueAsync(Guid requestId, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(requestId, ct).AsTask();
}

public sealed class InProcessTriageWorker(InProcessTriageQueue queue, IServiceScopeFactory scopes, ILogger<InProcessTriageWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TriageService>().ProcessAsync(id, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Triage failed for {RequestId}", id);
            }
        }
    }
}

/// <summary>Local stand-in for Service Bus scheduled messages: waits, then runs the check in a fresh scope.</summary>
public sealed class LocalEscalationScheduler(IServiceScopeFactory scopes, TimeProvider clock, ILogger<LocalEscalationScheduler> log)
    : IEscalationScheduler
{
    public Task ScheduleAsync(Guid requestId, DateTimeOffset at, CancellationToken ct = default)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var delay = at - clock.GetUtcNow();
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, clock);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SweepService>().CheckEscalationAsync(requestId);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Escalation check for {RequestId} failed", requestId);
            }
        });
        return Task.CompletedTask;
    }
}

public sealed class LocalPhotoStore(string root) : IPhotoStore
{
    public async Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct = default)
    {
        Directory.CreateDirectory(root);
        var name = $"{Guid.NewGuid():N}{Extension(contentType)}";
        await using var file = File.Create(Path.Combine(root, name));
        await content.CopyToAsync(file, ct);
        return name;
    }

    public Task DeleteAsync(string blobName, CancellationToken ct = default)
    {
        File.Delete(Path.Combine(root, Path.GetFileName(blobName)));
        return Task.CompletedTask;
    }

    internal static string Extension(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => ".jpg",
    };
}

/// <summary>
/// Keyword rules used when no LLM is configured (local runs, tests, or as a deliberate cost-free mode).
/// Deliberately simple: it exists so the pipeline works end to end, not to compete with the model.
/// </summary>
public sealed class KeywordClassifier : IRequestClassifier
{
    private static readonly (Department Dept, string[] Words)[] Rules =
    [
        (Department.Technical, ["klima", "air condition", "klimaanlage", "кондиционер", "tv", "fernseh", "телевизор",
            "su akmıyor", "musluk", "tap", "wasserhahn", "кран", "ampul", "light", "licht", "свет", "wifi", "wlan", "интернет", "bozuk", "broken", "kaputt", "сломан"]),
        (Department.Housekeeping, ["havlu", "towel", "handtuch", "handtü", "полотенц", "temizl", "clean", "reinig", "убор",
            "çarşaf", "sheet", "bettwäsche", "постел", "yastık", "pillow", "kissen", "подушк"]),
        (Department.FoodAndBeverage, ["yemek", "food", "essen", "еда", "oda servisi", "room service", "zimmerservice", "rum servis",
            "minibar", "içecek", "drink", "getränk", "напит"]),
        (Department.FrontOffice, ["fatura", "bill", "rechnung", "счёт", "check-out", "checkout", "transfer", "taksi", "taxi", "такси", "anahtar", "key", "schlüssel", "ключ"]),
    ];

    private static readonly string[] UrgentWords =
        ["acil", "urgent", "dringend", "срочно", "su bastı", "flood", "überschwemm", "затоп", "yangın", "fire", "feuer", "пожар", "kilitli kaldım", "locked in"];

    public Task<TriageDecision> ClassifyAsync(string text, string language, CancellationToken ct = default)
    {
        var lower = text.ToLowerInvariant();
        var dept = Rules.FirstOrDefault(r => r.Words.Any(lower.Contains)).Dept; // default(Department) = FrontOffice
        var priority = UrgentWords.Any(lower.Contains) ? Priority.Urgent : Priority.Normal;
        var summary = language == "tr" ? text : $"[{language}] {text}";
        return Task.FromResult(new TriageDecision(dept, priority, summary));
    }
}
