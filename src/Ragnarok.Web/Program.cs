using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Ragnarok.Application;
using Ragnarok.Infrastructure;
using Ragnarok.Infrastructure.Persistence;
using Ragnarok.Web;
using Ragnarok.Web.Api;
using Ragnarok.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

// REST API for other applications: JSON with enum names, OpenAPI description, optional key and CORS.
builder.Services.Configure<ApiOptions>(builder.Configuration.GetSection(ApiOptions.SectionName));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
var allowedOrigins = (builder.Configuration.GetSection($"{ApiOptions.SectionName}:AllowedOrigins").Get<string[]>() ?? [])
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .ToArray();
builder.Services.AddCors(o => o.AddPolicy(ApiEndpoints.CorsPolicy, p =>
{
    // Without configured origins no other web site may call the API from a browser.
    if (allowedOrigins.Length > 0)
    {
        p.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
    }
}));

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services, app.Services.GetRequiredService<IOptions<StorageOptions>>().Value);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseCors();
app.UseAntiforgery();
app.MapStaticAssets();

// Liveness: the web app itself. Readiness: Ollama, Qdrant and PaddleOCR answer.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("dependency"),
    ResponseWriter = HealthResponseWriter.WriteAsync,
});

app.MapOpenApi();
app.MapRagnarokApi(app.Configuration.GetValue("Upload:MaxFileSizeMb", 100));
app.MapFeedbackDownload();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();

/// <summary>Entry point; partial so integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
