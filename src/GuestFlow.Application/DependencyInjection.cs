using GuestFlow.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;

namespace GuestFlow.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, RetentionOptions? retention = null)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(SlaPolicy.Default);
        services.AddSingleton(retention ?? new RetentionOptions());
        services.AddScoped<RequestService>();
        services.AddScoped<TriageService>();
        services.AddScoped<SweepService>();
        return services;
    }
}
