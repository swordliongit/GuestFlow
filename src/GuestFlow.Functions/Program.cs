using GuestFlow.Application;
using GuestFlow.Infrastructure;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

var retention = builder.Configuration.GetSection(RetentionOptions.Section).Get<RetentionOptions>() ?? new RetentionOptions();
builder.Services.AddApplication(retention);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddClassifier(builder.Configuration);
builder.Services.AddQueueAndStorage(builder.Configuration, Path.Combine(Path.GetTempPath(), "guestflow-photos"));

builder.Build().Run();
