using Microsoft.Extensions.DependencyInjection;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;

namespace Ragnarok.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ChatService>();
        services.AddScoped<ChatSessionService>();
        services.AddScoped<DocumentService>();
        services.AddScoped<IngestionService>();
        return services;
    }
}
