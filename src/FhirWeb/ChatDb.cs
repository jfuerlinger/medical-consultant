using FhirData;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FhirWeb;

/// <summary>Eine gespeicherte Runde (Tabelle chat_rounds).</summary>
public sealed class ChatRoundEntity
{
    public long Id { get; set; }
    public string PatientId { get; set; } = "";
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTimeOffset AskedAt { get; set; }
    public List<ToolCallEntity> ToolCalls { get; set; } = [];
}

/// <summary>Ein gespeicherter Tool-Aufruf einer Runde (Tabelle chat_tool_calls); Dauer in Ticks.</summary>
public sealed class ToolCallEntity
{
    public long Id { get; set; }
    public long RoundId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Result { get; set; } = "";
    public long DurationTicks { get; set; }
}

/// <summary>Eine Einstellung der Web-UI als Schlüssel/Wert (Tabelle app_settings), z. B. key "model".</summary>
public sealed class AppSettingEntity
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>Chat-Verlauf und Einstellungen in der Datenbank chat. Providerneutral (PostgreSQL im Betrieb, SQLite in den Tests).</summary>
public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    public DbSet<ChatRoundEntity> Rounds => Set<ChatRoundEntity>();
    public DbSet<ToolCallEntity> ToolCalls => Set<ToolCallEntity>();
    public DbSet<AppSettingEntity> AppSettings => Set<AppSettingEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ChatRoundEntity>(round =>
        {
            round.ToTable("chat_rounds");
            round.HasKey(r => r.Id);
            round.Property(r => r.Id).ValueGeneratedOnAdd();
            round.HasIndex(r => r.PatientId);
            round.HasMany(r => r.ToolCalls).WithOne().HasForeignKey(c => c.RoundId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ToolCallEntity>(call =>
        {
            call.ToTable("chat_tool_calls");
            call.HasKey(c => c.Id);
            call.Property(c => c.Id).ValueGeneratedOnAdd();
        });
        modelBuilder.Entity<AppSettingEntity>(setting =>
        {
            setting.ToTable("app_settings");
            setting.HasKey(s => s.Key);
            setting.Property(s => s.Key).HasColumnName("key");
            setting.Property(s => s.Value).HasColumnName("value");
        });
    }
}

/// <summary>Verlauf in der Datenbank (Singleton): überlebt Neustarts. Ein kurzlebiger Kontext je Aufruf;
/// prepareSchema läuft vor dem ersten erfolgreichen Zugriff (im Betrieb Migrate mit den Migrations aus Migrations/,
/// die für PostgreSQL erzeugt sind; die SQLite-Tests legen das Schema per EnsureCreated an).</summary>
public sealed class EfChatStore(IDbContextFactory<ChatDbContext> factory, Action<DatabaseFacade> prepareSchema) : IChatStore
{
    readonly Lock schemaLock = new();
    volatile bool schemaReady;

    public IReadOnlyList<ChatRound> GetRounds(string patientId)
    {
        using var db = Open();
        return db.Rounds.AsNoTracking()
            .Where(r => r.PatientId == patientId)
            .OrderBy(r => r.Id)
            .Include(r => r.ToolCalls.OrderBy(c => c.Position))
            .AsEnumerable()
            .Select(r => new ChatRound(r.Question, r.Answer, r.Model, r.AskedAt,
                r.ToolCalls.Select(c => new ToolCallRecord(c.Name, c.Arguments, c.Result, TimeSpan.FromTicks(c.DurationTicks))).ToList()))
            .ToList();
    }

    public void Append(string patientId, ChatRound round)
    {
        using var db = Open();
        db.Rounds.Add(new ChatRoundEntity
        {
            PatientId = patientId,
            Question = round.Question,
            Answer = round.Answer,
            Model = round.Model,
            // Npgsql nimmt bei timestamptz nur Offset 0 an
            AskedAt = round.AskedAt.ToUniversalTime(),
            ToolCalls = round.ToolCalls.Select((c, i) => new ToolCallEntity
            {
                Position = i,
                Name = c.Name,
                Arguments = c.Arguments,
                Result = c.Result,
                DurationTicks = c.Duration.Ticks,
            }).ToList(),
        });
        db.SaveChanges();
    }

    public void Clear(string patientId)
    {
        using var db = Open();
        var rounds = db.Rounds.Where(r => r.PatientId == patientId).Include(r => r.ToolCalls).ToList();
        if (rounds.Count == 0) return;
        db.Rounds.RemoveRange(rounds);
        db.SaveChanges();
    }

    ChatDbContext Open()
    {
        var db = factory.CreateDbContext();
        if (schemaReady) return db;
        try
        {
            // Erst nach Erfolg merken; scheitert es, versucht es der nächste Zugriff erneut
            lock (schemaLock)
            {
                if (!schemaReady)
                {
                    prepareSchema(db.Database);
                    schemaReady = true;
                }
            }
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}

/// <summary>Einstellungen in der Datenbank (Singleton): überleben Neustarts. Ein kurzlebiger Kontext je Aufruf;
/// prepareSchema läuft wie bei <see cref="EfChatStore"/> vor dem ersten erfolgreichen Zugriff.</summary>
public sealed class EfSettingsStore(IDbContextFactory<ChatDbContext> factory, Action<DatabaseFacade> prepareSchema) : ISettingsStore
{
    const string ModelKey = "model";

    readonly Lock schemaLock = new();
    volatile bool schemaReady;

    public string? GetModel()
    {
        using var db = Open();
        return db.AppSettings.AsNoTracking().Where(s => s.Key == ModelKey).Select(s => s.Value).SingleOrDefault();
    }

    public void SetModel(string model)
    {
        using var db = Open();
        var setting = db.AppSettings.Find(ModelKey);
        if (setting is null) db.AppSettings.Add(new AppSettingEntity { Key = ModelKey, Value = model });
        else setting.Value = model;
        db.SaveChanges();
    }

    ChatDbContext Open()
    {
        var db = factory.CreateDbContext();
        if (schemaReady) return db;
        try
        {
            // Erst nach Erfolg merken; scheitert es, versucht es der nächste Zugriff erneut
            lock (schemaLock)
            {
                if (!schemaReady)
                {
                    prepareSchema(db.Database);
                    schemaReady = true;
                }
            }
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}
