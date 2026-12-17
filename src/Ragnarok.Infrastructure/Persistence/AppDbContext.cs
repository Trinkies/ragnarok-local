using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Domain;

namespace Ragnarok.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<Document> Documents => Set<Document>();

    public DbSet<Library> Libraries => Set<Library>();

    public DbSet<ChatSession> ChatSessions => Set<ChatSession>();

    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Document>(e =>
        {
            e.HasKey(d => d.Id);
            e.Property(d => d.FileName).HasMaxLength(260).IsRequired();
            e.Property(d => d.StoragePath).HasMaxLength(400).IsRequired();
            e.Property(d => d.Sha256).HasMaxLength(64).IsRequired();
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(d => d.Priority).HasConversion<string>().HasMaxLength(16);
            e.Property(d => d.Error).HasMaxLength(2000);
            e.HasIndex(d => d.Sha256).IsUnique();
            e.HasIndex(d => d.UploadedAtUtc);
            e.HasIndex(d => d.LibraryId);
            e.HasOne<Library>().WithMany().HasForeignKey(d => d.LibraryId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Library>(e =>
        {
            e.HasKey(l => l.Id);
            e.Property(l => l.Name).HasMaxLength(Library.MaxNameLength).IsRequired();
            e.Property(l => l.Glossary).HasMaxLength(Glossary.MaxLength);
            e.HasIndex(l => l.Name).IsUnique();
        });

        modelBuilder.Entity<ChatSession>(e =>
        {
            e.HasKey(s => s.Id);
            e.Property(s => s.Title).HasMaxLength(ChatSession.MaxTitleLength).IsRequired();
            e.HasIndex(s => s.UpdatedAtUtc);
            e.HasIndex(s => s.LibraryId);
            e.Property(s => s.SearchMode).HasConversion<string>().HasMaxLength(16);
            e.HasOne<Library>().WithMany().HasForeignKey(s => s.LibraryId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(s => s.Messages)
                .WithOne()
                .HasForeignKey(m => m.ChatSessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessage>(e =>
        {
            e.HasKey(m => m.Id);
            e.Property(m => m.Role).HasConversion<string>().HasMaxLength(20);
            e.Property(m => m.Rating).HasConversion<string>().HasMaxLength(16);
            e.Property(m => m.Content).IsRequired();
            e.HasIndex(m => new { m.ChatSessionId, m.CreatedAtUtc });
        });
    }
}

/// <summary>Adapts EF Core's pooled factory to the application's port.</summary>
public sealed class AppDbContextFactory(IDbContextFactory<AppDbContext> factory) : IAppDbContextFactory
{
    public async Task<IAppDbContext> CreateAsync(CancellationToken ct) => await factory.CreateDbContextAsync(ct);
}
