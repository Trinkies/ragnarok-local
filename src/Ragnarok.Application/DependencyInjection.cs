using Microsoft.Extensions.DependencyInjection;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Feedback;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Libraries;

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
        services.AddScoped<LibraryService>();
        services.AddScoped<FeedbackService>();
        return services;
    }
}
