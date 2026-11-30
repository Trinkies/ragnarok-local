using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Infrastructure.Persistence;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Root for the SQLite database and uploaded PDFs. Mounted as a volume in Docker.</summary>
    public string DataDirectory { get; set; } = "data";
}

/// <summary>Stores uploads under data/documents with a generated name; the original name only lives in the database.</summary>
public sealed class LocalDocumentFileStore(IOptions<StorageOptions> options) : IDocumentFileStore
{
    private readonly string _root = Path.GetFullPath(Path.Combine(options.Value.DataDirectory, "documents"));

    public string GetAbsolutePath(string storagePath)
    {
        var full = Path.GetFullPath(Path.Combine(_root, storagePath));

        // Defence in depth against path traversal via a manipulated database row.
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Storage path points outside the document directory.");
        }

        return full;
    }

    public async Task<StoredFile> SaveAsync(string originalFileName, Stream content, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var storagePath = $"{Guid.NewGuid():N}.pdf";
        var target = GetAbsolutePath(storagePath);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long size = 0;

        await using (var output = File.Create(target))
        {
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                size += read;
            }
        }

        var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
        return new StoredFile(storagePath, hash, size);
    }

    public void Delete(string storagePath)
    {
        var path = GetAbsolutePath(storagePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
