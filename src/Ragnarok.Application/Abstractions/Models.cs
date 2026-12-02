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

/// <summary>A chunk to store: dense embedding for the semantic search, sparse keyword vector for the lexical one.</summary>
public sealed record VectorRecord(Guid Id, float[] Vector, ChunkPayload Payload, SparseVector? Keywords = null);

/// <summary>Sparse vector: term hashes (sorted, distinct) and their weights.</summary>
public sealed record SparseVector(IReadOnlyList<uint> Indices, IReadOnlyList<float> Values)
{
    public bool IsEmpty => Indices.Count == 0;
}

public sealed record SearchHit(ChunkPayload Payload, float Score);

public sealed record StoredFile(string StoragePath, string Sha256, long SizeBytes);
