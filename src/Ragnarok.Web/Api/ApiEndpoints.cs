using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Feedback;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Libraries;
using Ragnarok.Domain;

namespace Ragnarok.Web.Api;

public sealed record CreateLibraryRequest(string Name);

public sealed record SetGlossaryRequest(string? Glossary);

/// <summary>Starts a conversation. SearchMode: Hybrid (default), Semantic or Keyword.</summary>
public sealed record CreateConversationRequest(Guid? LibraryId, SearchMode? SearchMode = null);

public sealed record AssignLibraryRequest(Guid? LibraryId);

/// <summary>Excluded, Supplementary, Normal or Authoritative.</summary>
public sealed record SetPriorityRequest(DocumentPriority Priority);

public sealed record SetPublishedOnRequest(DateOnly? PublishedOn);

/// <summary>Helpful, NotHelpful, or null to remove the rating.</summary>
public sealed record RateRequest(AnswerRating? Rating);

public sealed record ConversationResponse(Guid Id, Guid? LibraryId, SearchMode SearchMode);

public sealed record AskRequest(string Question, Guid? LibraryId = null, SearchMode? SearchMode = null);

/// <summary>A complete answer. <see cref="Sources"/> holds only the sources the answer actually used.</summary>
public sealed record AnswerResponse(Guid ConversationId, Guid MessageId, string Answer, IReadOnlyList<SourceRef> Sources);

/// <summary>
/// REST API for other applications (web sites, tools, scripts). Thin adapter over the same use cases as the
/// Blazor UI: no logic of its own, so UI and API always behave alike. Described at <c>/openapi/v1.json</c>.
/// </summary>
public static class ApiEndpoints
{
    public const string CorsPolicy = "api";

    // Readable download: indented, umlauts as they are.
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IEndpointRouteBuilder MapRagnarokApi(this IEndpointRouteBuilder app, int maxUploadMb)
    {
        var api = app.MapGroup("/api")
            .AddEndpointFilter<ApiKeyFilter>()
            .RequireCors(CorsPolicy);

        var libraries = api.MapGroup("/libraries").WithTags("Libraries");
        libraries.MapGet("/", (LibraryService service, CancellationToken ct) => service.ListAsync(ct))
            .WithSummary("Lists libraries with their number of documents.");
        libraries.MapPost("/", CreateLibraryAsync).WithSummary("Creates a library.");
        libraries.MapDelete("/{id:guid}", DeleteLibraryAsync).WithSummary("Deletes an empty library.");
        libraries.MapPut("/{id:guid}/glossary", SetGlossaryAsync)
            .WithSummary("Sets terms that mean the same in this library, one group per line (\"Emberwatch = Glutwacht\"); empty removes them.");

        var documents = api.MapGroup("/documents").WithTags("Documents");
        documents.MapGet("/", (DocumentService service, Guid? libraryId, CancellationToken ct) => service.ListAsync(libraryId, ct))
            .WithSummary("Lists documents, optionally of one library.");
        documents.MapPost("/", UploadAsync)
            .WithSummary("Uploads a PDF (multipart field 'file', optional 'libraryId'); it is processed in the background.")
            // API clients send no antiforgery token; access is controlled by the bound port and the optional API key.
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(maxUploadMb * 1024L * 1024L));
        documents.MapPut("/{id:guid}/library", AssignLibraryAsync).WithSummary("Moves a document into a library (null: none).");
        documents.MapPut("/{id:guid}/priority", async (Guid id, SetPriorityRequest body, DocumentService service, CancellationToken ct) =>
                await service.SetPriorityAsync(id, body.Priority, ct) ? Results.NoContent() : Results.NotFound())
            .WithSummary("Sets how answers weigh the document: Authoritative wins when sources disagree, Supplementary yields, Excluded is not searched.");
        documents.MapPut("/{id:guid}/published", SetPublishedOnAsync)
            .WithSummary("Sets when the document was published (yyyy-MM-dd, null: unknown). Among sources of equal standing the newer wins when they disagree.");
        documents.MapDelete("/{id:guid}", async (Guid id, DocumentService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return TypedResults.NoContent();
        }).WithSummary("Deletes a document and its vectors.");

        var conversations = api.MapGroup("/conversations").WithTags("Conversations");
        conversations.MapPost("/", CreateConversationAsync).WithSummary("Starts a conversation, optionally limited to a library.");
        conversations.MapGet("/{id:guid}/messages", GetMessagesAsync).WithSummary("Returns the messages of a conversation.");
        conversations.MapDelete("/{id:guid}", DeleteConversationAsync).WithSummary("Deletes a conversation with its messages.");
        conversations.MapPost("/{id:guid}/messages", AskInConversationAsync)
            .WithSummary("Asks a question in a conversation and returns the complete answer.");
        conversations.MapPost("/{id:guid}/messages/stream", StreamAsync)
            .WithSummary("Asks a question and streams the answer as server-sent events: sources, token…, done.");

        api.MapPut("/messages/{id:guid}/rating", async (Guid id, RateRequest body, ChatSessionService sessions, CancellationToken ct) =>
                await sessions.RateAsync(id, body.Rating, ct) ? Results.NoContent() : Results.NotFound())
            .WithTags("Feedback")
            .WithSummary("Rates an answer (Helpful, NotHelpful, null removes the rating).");
        api.MapGet("/feedback", (FeedbackService service, CancellationToken ct) => service.ListAsync(ct))
            .WithTags("Feedback")
            .WithSummary("Rated answers with their questions, newest first.");
        api.MapGet("/feedback/eval-cases", async (FeedbackService service, CancellationToken ct) =>
                FeedbackService.ToEvalCases(await service.ListAsync(ct)))
            .WithTags("Feedback")
            .WithSummary("Rated answers as drafts for the evaluation question set (format of tests/e2e/eval-set.json).");

        api.MapPost("/ask", AskAsync)
            .WithTags("Conversations")
            .WithSummary("One-shot question: starts a new conversation (optionally in a library) and returns the answer.");

        return app;
    }

    /// <summary>Download for the feedback page; outside /api so the browser link works without an API key.</summary>
    public static IEndpointRouteBuilder MapFeedbackDownload(this IEndpointRouteBuilder app)
    {
        app.MapGet("/admin/feedback/eval-cases.json", async (FeedbackService service, HttpContext http, CancellationToken ct) =>
        {
            var drafts = FeedbackService.ToEvalCases(await service.ListAsync(ct));
            http.Response.Headers.ContentDisposition = "attachment; filename=eval-cases.json";
            return TypedResults.Text(JsonSerializer.Serialize(drafts, ExportJson), "application/json; charset=utf-8");
        }).ExcludeFromDescription();
        return app;
    }

    private static async Task<Results<Created<LibraryDto>, Conflict<string>, BadRequest<string>>> CreateLibraryAsync(
        CreateLibraryRequest request, LibraryService service, CancellationToken ct)
    {
        var result = await service.CreateAsync(request.Name, ct);
        return result.Outcome switch
        {
            LibraryOutcome.Created => TypedResults.Created(
                $"/api/libraries/{result.LibraryId}", new LibraryDto(result.LibraryId!.Value, Library.NormalizeName(request.Name)!, 0)),
            LibraryOutcome.Duplicate => TypedResults.Conflict(result.Message),
            _ => TypedResults.BadRequest(result.Message),
        };
    }

    private static async Task<Results<NoContent, NotFound<string>, BadRequest<string>>> SetGlossaryAsync(
        Guid id, SetGlossaryRequest body, LibraryService service, CancellationToken ct)
    {
        var result = await service.SetGlossaryAsync(id, body.Glossary, ct);
        return result.Outcome switch
        {
            LibraryOutcome.Updated => TypedResults.NoContent(),
            LibraryOutcome.NotFound => TypedResults.NotFound(result.Message),
            _ => TypedResults.BadRequest(result.Message),
        };
    }

    private static async Task<Results<NoContent, NotFound<string>, Conflict<string>>> DeleteLibraryAsync(
        Guid id, LibraryService service, CancellationToken ct)
    {
        var result = await service.DeleteAsync(id, ct);
        return result.Outcome switch
        {
            LibraryOutcome.Deleted => TypedResults.NoContent(),
            LibraryOutcome.NotFound => TypedResults.NotFound(result.Message),
            _ => TypedResults.Conflict(result.Message),
        };
    }

    private static async Task<Results<Accepted<UploadResult>, Conflict<UploadResult>, BadRequest<UploadResult>>> UploadAsync(
        IFormFile file, [FromForm] Guid? libraryId, DocumentService service, CancellationToken ct)
    {
        // The service checks the PDF header and computes a hash, so it needs a seekable stream.
        var tempPath = Path.GetTempFileName();
        await using var temp = new FileStream(
            tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        await file.CopyToAsync(temp, ct);
        temp.Position = 0;

        var result = await service.UploadAsync(file.FileName, temp, libraryId, ct);
        return result.Outcome switch
        {
            UploadOutcome.Queued => TypedResults.Accepted($"/api/documents?id={result.DocumentId}", result),
            UploadOutcome.Duplicate => TypedResults.Conflict(result),
            _ => TypedResults.BadRequest(result),
        };
    }

    private static async Task<Results<NoContent, NotFound, BadRequest<string>>> SetPublishedOnAsync(
        Guid id, SetPublishedOnRequest body, DocumentService service, TimeProvider clock, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (body.PublishedOn > today)
        {
            return TypedResults.BadRequest("The publication date lies in the future.");
        }

        return await service.SetPublishedOnAsync(id, body.PublishedOn, today, ct) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<Results<NoContent, NotFound>> AssignLibraryAsync(
        Guid id, AssignLibraryRequest body, DocumentService service, CancellationToken ct) =>
        await service.AssignLibraryAsync(id, body.LibraryId, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static async Task<Results<Created<ConversationResponse>, BadRequest<string>>> CreateConversationAsync(
        CreateConversationRequest request, ChatSessionService sessions, LibraryService libraries, CancellationToken ct)
    {
        if (request.LibraryId is { } libraryId && !await libraries.ExistsAsync(libraryId, ct))
        {
            return TypedResults.BadRequest("Unknown library.");
        }

        var mode = request.SearchMode ?? SearchMode.Hybrid;
        var id = await sessions.CreateAsync(request.LibraryId, mode, ct);
        return TypedResults.Created($"/api/conversations/{id}", new ConversationResponse(id, request.LibraryId, mode));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteConversationAsync(
        Guid id, ChatSessionService sessions, CancellationToken ct)
    {
        if (!await sessions.ExistsAsync(id, ct))
        {
            return TypedResults.NotFound();
        }

        await sessions.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<IReadOnlyList<ChatMessageDto>>, NotFound>> GetMessagesAsync(
        Guid id, ChatSessionService sessions, CancellationToken ct)
    {
        if (!await sessions.ExistsAsync(id, ct))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await sessions.GetMessagesAsync(id, ct));
    }

    private static async Task<Results<Ok<AnswerResponse>, NotFound, BadRequest<string>>> AskInConversationAsync(
        Guid id, AskRequest request, ChatService chat, ChatSessionService sessions, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return TypedResults.BadRequest("Question must not be empty.");
        }

        if (!await sessions.ExistsAsync(id, ct))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await CollectAnswerAsync(chat, id, request.Question, ct));
    }

    private static async Task<Results<Ok<AnswerResponse>, BadRequest<string>>> AskAsync(
        AskRequest request, ChatService chat, ChatSessionService sessions, LibraryService libraries, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return TypedResults.BadRequest("Question must not be empty.");
        }

        if (request.LibraryId is { } libraryId && !await libraries.ExistsAsync(libraryId, ct))
        {
            return TypedResults.BadRequest("Unknown library.");
        }

        var id = await sessions.CreateAsync(request.LibraryId, request.SearchMode ?? SearchMode.Hybrid, ct);
        return TypedResults.Ok(await CollectAnswerAsync(chat, id, request.Question, ct));
    }

    private static async Task<Results<ServerSentEventsResult<object>, NotFound, BadRequest<string>>> StreamAsync(
        Guid id, AskRequest request, ChatService chat, ChatSessionService sessions, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return TypedResults.BadRequest("Question must not be empty.");
        }

        if (!await sessions.ExistsAsync(id, ct))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.ServerSentEvents(ToServerSentEvents(chat.AskAsync(id, request.Question, ct), ct));
    }

    /// <summary>event "sources": all retrieved sources; "token": answer text; "done": message id and the used sources.</summary>
    private static async IAsyncEnumerable<SseItem<object>> ToServerSentEvents(
        IAsyncEnumerable<ChatEvent> events, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chatEvent in events.WithCancellation(ct))
        {
            yield return chatEvent switch
            {
                SourcesFound found => new SseItem<object>(found.Sources, "sources"),
                TokenReceived token => new SseItem<object>(token.Text, "token"),
                AnswerCompleted done => new SseItem<object>(
                    new { done.MessageId, Sources = done.Sources.Where(s => s.Cited).ToList() }, "done"),
                _ => throw new InvalidOperationException($"Unknown chat event {chatEvent.GetType().Name}."),
            };
        }
    }

    private static async Task<AnswerResponse> CollectAnswerAsync(ChatService chat, Guid conversationId, string question, CancellationToken ct)
    {
        var answer = new StringBuilder();
        AnswerCompleted? completed = null;
        await foreach (var chatEvent in chat.AskAsync(conversationId, question, ct))
        {
            switch (chatEvent)
            {
                case TokenReceived token:
                    answer.Append(token.Text);
                    break;
                case AnswerCompleted done:
                    completed = done;
                    break;
            }
        }

        var sources = completed?.Sources.Where(s => s.Cited).ToList() ?? [];
        return new AnswerResponse(conversationId, completed?.MessageId ?? Guid.Empty, answer.ToString(), sources);
    }
}
