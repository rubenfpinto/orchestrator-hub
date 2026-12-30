using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Orchestrator.Hub.Data;

public sealed class HubDb(DbContextOptions<HubDb> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<PairingCode> PairingCodes => Set<PairingCode>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<AccountLimit> AccountLimits => Set<AccountLimit>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<PushDevice>().HasIndex(d => d.Endpoint).IsUnique();
        builder.Entity<AccountLimit>().HasKey(l => l.Account);
        builder.Entity<PairingCode>().HasIndex(c => c.CodeHash).IsUnique();
    }
}

/// <summary>Uma equipa é um PC com um runner emparelhado.</summary>
public sealed class Team
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string MachineName { get; set; }
    /// <summary>SHA-256 do segredo do runner. O segredo em si só existe no PC.</summary>
    public required string TokenHash { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
}

public sealed class PairingCode
{
    public int Id { get; init; }
    public required string CodeHash { get; init; }
    public required DateTime ExpiresAt { get; init; }
}

public sealed class PushDevice
{
    public int Id { get; init; }
    public required string UserId { get; set; }
    public required string Endpoint { get; init; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public required string Language { get; set; }
}

/// <summary>Só as contas com um limite escolhido.</summary>
public sealed class AccountLimit
{
    /// <summary>Identificador que os runners calculam; não diz qual é a conta.</summary>
    public required string Account { get; init; }
    public required int Max { get; set; }
}

public sealed class AuditEntry
{
    public int Id { get; init; }
    public DateTime At { get; init; } = DateTime.UtcNow;
    public required string Action { get; init; }
    public Guid? TeamId { get; init; }
    public string? Detail { get; init; }
    public string? Address { get; init; }
}
