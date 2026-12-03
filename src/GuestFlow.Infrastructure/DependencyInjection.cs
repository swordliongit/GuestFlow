using Anthropic;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using GuestFlow.Application;
using GuestFlow.Infrastructure.Ai;
using GuestFlow.Infrastructure.Azure;
using GuestFlow.Infrastructure.Local;
using GuestFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuestFlow.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Database:Provider = SqlServer (Azure SQL) or Sqlite (local, zero setup).
    /// Migrations are written for SQL Server; Sqlite builds its schema from the model.
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration config)
    {
        var provider = config["Database:Provider"] ?? "Sqlite";
        var connection = config.GetConnectionString("GuestFlow")
            ?? throw new InvalidOperationException("Connection string 'GuestFlow' is not configured.");

        services.AddDbContext<AppDbContext>(o => _ = provider switch
        {
            "SqlServer" => o.UseSqlServer(connection, sql => sql.EnableRetryOnFailure()),
            "Sqlite" => o.UseSqlite(connection),
            _ => throw new InvalidOperationException($"Unknown Database:Provider '{provider}'."),
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        return services;
    }

    /// <summary>
    /// Azure:ServiceBusNamespace / Azure:BlobEndpoint set: Service Bus and Blob Storage, authenticated with
    /// the app's managed identity (Azure:ClientId), no connection strings or keys.
    /// Not set: in-process queue and local disk, so the app runs on a laptop with no cloud account.
    /// </summary>
    public static IServiceCollection AddQueueAndStorage(this IServiceCollection services, IConfiguration config, string localPhotoRoot)
    {
        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = config["Azure:ClientId"],
        });

        var ns = config["Azure:ServiceBusNamespace"];
        if (string.IsNullOrWhiteSpace(ns))
        {
            services.AddSingleton<InProcessTriageQueue>();
            services.AddSingleton<ITriageQueue>(sp => sp.GetRequiredService<InProcessTriageQueue>());
            services.AddHostedService<InProcessTriageWorker>();
            services.AddSingleton<IEscalationScheduler, LocalEscalationScheduler>();
        }
        else
        {
            services.AddSingleton(new ServiceBusClient(ns, credential));
            services.AddSingleton<ITriageQueue>(sp => new ServiceBusTriageQueue(
                sp.GetRequiredService<ServiceBusClient>().CreateSender(ServiceBusTriageQueue.QueueName)));
            services.AddSingleton<IEscalationScheduler>(sp => new ServiceBusEscalationScheduler(
                sp.GetRequiredService<ServiceBusClient>().CreateSender(ServiceBusEscalationScheduler.QueueName)));
        }

        var blobEndpoint = config["Azure:BlobEndpoint"];
        if (string.IsNullOrWhiteSpace(blobEndpoint))
        {
            services.AddSingleton<IPhotoStore>(new LocalPhotoStore(localPhotoRoot));
        }
        else
        {
            var container = new BlobServiceClient(new Uri(blobEndpoint), credential).GetBlobContainerClient(BlobPhotoStore.ContainerName);
            services.AddSingleton<IPhotoStore>(new BlobPhotoStore(container));
        }
        return services;
    }

    /// <summary>
    /// Claude when an API key is configured (Anthropic:ApiKey, from Key Vault in Azure);
    /// otherwise the free keyword rules, so the app always runs.
    /// </summary>
    public static IServiceCollection AddClassifier(this IServiceCollection services, IConfiguration config)
    {
        var keyword = new KeywordClassifier();
        var apiKey = config["Anthropic:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            services.AddSingleton<IRequestClassifier>(keyword);
            return services;
        }

        var options = config.GetSection(ClassifierOptions.Section).Get<ClassifierOptions>() ?? new ClassifierOptions();
        services.AddSingleton(options);
        services.AddSingleton(new AnthropicClient { ApiKey = apiKey, MaxRetries = 2 });
        services.AddSingleton<DailyBudget>();
        services.AddSingleton(new KeywordFallback(keyword));
        services.AddSingleton<IRequestClassifier, ClaudeClassifier>();
        return services;
    }
}
