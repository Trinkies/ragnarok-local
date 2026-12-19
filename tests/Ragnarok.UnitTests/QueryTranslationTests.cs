using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Options;

namespace Ragnarok.UnitTests;

public sealed class QueryTranslationTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeVectorStore _vectors = new();

    [Theory]
    [InlineData("Wie läuft ein Zug ab?", "German")]
    [InlineData("Welche Feinde gibt es im Grundspiel?", "German")]
    [InlineData("When a Hero is Activated, they may Move and then either Search or make an Attack.", "English")]
    [InlineData("Comment se déroule un tour de jeu ?", "French")]
    [InlineData("Kronenfeld", null)]
    public void Detect_TellsTheLanguageFromCommonWords(string text, string? language)
    {
        Assert.Equal(language, TextLanguage.Detect(text));
    }

    [Fact]
    public void ParseReply_UnchangedOrUnusableReply_IsNoTranslation()
    {
        Assert.Equal("How does a turn work?", QueryTranslator.ParseReply("\"How does a turn work?\"", "Wie läuft ein Zug ab?"));
        Assert.Null(QueryTranslator.ParseReply("Wie läuft ein Zug ab?", "Wie läuft ein Zug ab?"));
        Assert.Null(QueryTranslator.ParseReply("", "Wie läuft ein Zug ab?"));
    }

    [Fact]
    public async Task AskAsync_QuestionInAnotherLanguageThanTheDocuments_AlsoSearchesTheTranslation()
    {
        // Real case: German questions against English rulebooks; "Wie läuft ein Zug ab?" found "Bounce" and
        // "Depth Track" before "Hero Activation".
        _vectors.Hits = [Hit("When a Hero is Activated, they may Move and then either Search or make an Attack.")];
        var model = new FakeChatModel("Antwort [1].") { TranslateReply = "How does a turn work?" };

        await AskAsync(model, "Wie läuft ein Zug ab?");

        var prompt = Assert.Single(model.TranslatePrompts);
        Assert.Contains("Target language: English", prompt[^1].Content, StringComparison.Ordinal);
        Assert.Equal(["Wie läuft ein Zug ab?", "How does a turn work?"], _embeddings.Inputs);
        Assert.Equal("Wie läuft ein Zug ab?", model.LastPrompt![^1].Content); // answered as asked
    }

    [Fact]
    public async Task AskAsync_SameLanguage_DoesNotTranslate()
    {
        _vectors.Hits = [Hit("Zu Beginn der Runde wird der Startspieler bestimmt und die Marker werden umgedreht.")];
        var model = new FakeChatModel("Antwort [1].");

        await AskAsync(model, "Wie läuft eine Runde ab?");

        Assert.Empty(model.TranslatePrompts);
        Assert.Single(_embeddings.Inputs);
    }

    private async Task AskAsync(FakeChatModel model, string question)
    {
        var service = new ChatService(
            _db, _embeddings, _vectors, model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions()), TimeProvider.System, NullLogger<ChatService>.Instance);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        await foreach (var _ in service.AskAsync(sessionId, question, CancellationToken.None))
        {
        }
    }

    private static SearchHit Hit(string text) =>
        new(new ChunkPayload(Guid.NewGuid(), "rules.pdf", 13, 0, "Rulebook › HERO ACTIVATION\n" + text, IsOcr: false), 0.6f);

    public void Dispose() => _db.Dispose();
}
