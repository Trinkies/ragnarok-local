namespace Ragnarok.Application.Abstractions;

public sealed record PromptMessage(string Role, string Content)
{
    public static PromptMessage System(string content) => new("system", content);

    public static PromptMessage User(string content) => new("user", content);

    public static PromptMessage Assistant(string content) => new("assistant", content);
}

/// <summary>Metadata stored next to each vector so answers can cite their source.</summary>
public sealed record ChunkPayload(
    Guid DocumentId,
    string FileName,
    int PageNumber,
    int ChunkIndex,
    string Text,
    bool IsOcr);

public sealed record VectorRecord(Guid Id, float[] Vector, ChunkPayload Payload);

public sealed record SearchHit(ChunkPayload Payload, float Score);

public sealed record StoredFile(string StoragePath, string Sha256, long SizeBytes);
