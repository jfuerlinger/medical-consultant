using FhirWeb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FhirAgent.Tests;

/// <summary>Tests für den Chat-Verlauf in der Datenbank, gegen SQLite im Arbeitsspeicher (kein PostgreSQL nötig).</summary>
public sealed class EfChatStoreTests : IDisposable
{
    // Die Datenbank lebt so lange wie diese offene Verbindung
    readonly SqliteConnection connection = new("DataSource=:memory:");
    readonly EfChatStore store;

    public EfChatStoreTests()
    {
        connection.Open();
        store = NewStore();
    }

    public void Dispose() => connection.Dispose();

    EfChatStore NewStore() => new(new SqliteFactory(connection));

    sealed class SqliteFactory(SqliteConnection connection) : IDbContextFactory<ChatDbContext>
    {
        public ChatDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ChatDbContext>().UseSqlite(connection).Options);
    }

    static ChatRound Round(string question, DateTimeOffset? askedAt = null) =>
        new(question, $"Antwort auf {question}", "testmodell:latest", askedAt ?? DateTimeOffset.UnixEpoch,
            [new ToolCallRecord("get_conditions", """{"patient_id":"123"}""", "{}", TimeSpan.FromMilliseconds(400))]);

    [Fact]
    public void GetRounds_EmptyDatabase_CreatesSchemaAndIsEmpty()
    {
        Assert.Empty(store.GetRounds("123"));
    }

    [Fact]
    public void Append_OnEmptyDatabase_CreatesSchema()
    {
        store.Append("123", Round("Frage 1"));

        Assert.Equal("Frage 1", Assert.Single(store.GetRounds("123")).Question);
    }

    [Fact]
    public void Append_KeepsOrderPerPatient()
    {
        // Reihenfolge nach Einfügen, nicht nach AskedAt
        store.Append("123", Round("Frage 1", DateTimeOffset.UnixEpoch.AddDays(2)));
        store.Append("123", Round("Frage 2", DateTimeOffset.UnixEpoch.AddDays(1)));
        store.Append("123", Round("Frage 3", DateTimeOffset.UnixEpoch));

        Assert.Equal(["Frage 1", "Frage 2", "Frage 3"], store.GetRounds("123").Select(r => r.Question));
    }

    [Fact]
    public void Append_ReturnsRoundAndToolCallsComplete()
    {
        var round = new ChatRound("Welche Diagnosen?", "Hypertonie.", "testmodell:latest", DateTimeOffset.UnixEpoch,
        [
            new ToolCallRecord("get_patient", """{"patient_id":"123"}""", """{"name":"Anna"}""", TimeSpan.FromMilliseconds(123.4567)),
            new ToolCallRecord("get_conditions", """{"patient_id":"123"}""", """[{"code":"38341003"}]""", TimeSpan.FromSeconds(2)),
            new ToolCallRecord("get_medications", "{}", "", TimeSpan.Zero),
        ]);

        store.Append("123", round);
        var loaded = Assert.Single(store.GetRounds("123"));

        Assert.Equal(round.Question, loaded.Question);
        Assert.Equal(round.Answer, loaded.Answer);
        Assert.Equal(round.Model, loaded.Model);
        Assert.Equal(round.AskedAt, loaded.AskedAt);
        Assert.Equal(round.ToolCalls, loaded.ToolCalls);
    }

    [Fact]
    public void Rounds_AreSeparatedByPatientId()
    {
        store.Append("123", Round("Frage A"));
        store.Append("456", Round("Frage B"));

        Assert.Equal("Frage A", Assert.Single(store.GetRounds("123")).Question);
        Assert.Equal("Frage B", Assert.Single(store.GetRounds("456")).Question);
    }

    [Fact]
    public void Clear_RemovesOnlyThatPatient()
    {
        store.Append("123", Round("Frage A"));
        store.Append("456", Round("Frage B"));

        store.Clear("123");
        store.Clear("unbekannt");

        Assert.Empty(store.GetRounds("123"));
        Assert.Equal("Frage B", Assert.Single(store.GetRounds("456")).Question);
        Assert.Single(Assert.Single(store.GetRounds("456")).ToolCalls);
        // Tool-Aufrufe des gelöschten Patienten sind mit weg, nur der von 456 bleibt
        using var db = new SqliteFactory(connection).CreateDbContext();
        Assert.Equal(1, db.ToolCalls.Count());
    }

    [Fact]
    public void Clear_UnknownPatientOnEmptyDatabase_DoesNotThrow()
    {
        store.Clear("unbekannt");

        Assert.Empty(store.GetRounds("unbekannt"));
    }

    [Fact]
    public void NewStoreInstance_SeesSavedRounds()
    {
        store.Append("123", Round("Frage 1"));
        store.Append("123", Round("Frage 2"));

        var restarted = NewStore();

        var rounds = restarted.GetRounds("123");
        Assert.Equal(["Frage 1", "Frage 2"], rounds.Select(r => r.Question));
        Assert.Equal("get_conditions", Assert.Single(rounds[1].ToolCalls).Name);
    }

    [Fact]
    public void Append_AskedAtWithOffset_ReturnsSameInstant()
    {
        var askedAt = new DateTimeOffset(2026, 3, 1, 14, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234);

        store.Append("123", Round("Frage", askedAt));
        var loaded = Assert.Single(store.GetRounds("123")).AskedAt;

        Assert.Equal(askedAt.UtcDateTime, loaded.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, loaded.Offset);
    }

    [Fact]
    public void GetRounds_ReturnsSnapshot()
    {
        store.Append("123", Round("Frage 1"));
        var snapshot = store.GetRounds("123");

        store.Append("123", Round("Frage 2"));

        Assert.Single(snapshot);
    }
}
