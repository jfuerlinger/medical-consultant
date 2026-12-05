using FhirWeb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FhirAgent.Tests;

/// <summary>Tests für die Einstellungen in der Datenbank, gegen SQLite im Arbeitsspeicher (kein PostgreSQL nötig).</summary>
public sealed class EfSettingsStoreTests : IDisposable
{
    // Die Datenbank lebt so lange wie diese offene Verbindung
    readonly SqliteConnection connection = new("DataSource=:memory:");
    readonly EfSettingsStore store;

    public EfSettingsStoreTests()
    {
        connection.Open();
        store = NewStore();
    }

    public void Dispose() => connection.Dispose();

    // Die Migrations sind für PostgreSQL erzeugt; unter SQLite entsteht dasselbe Modell per EnsureCreated
    EfSettingsStore NewStore() => new(new SqliteFactory(connection), db => db.EnsureCreated());

    sealed class SqliteFactory(SqliteConnection connection) : IDbContextFactory<ChatDbContext>
    {
        public ChatDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<ChatDbContext>().UseSqlite(connection).Options);
    }

    [Fact]
    public void GetModel_EmptyDatabase_PreparesSchemaAndIsNull()
    {
        Assert.Null(store.GetModel());
    }

    [Fact]
    public void SetModel_ThenGetModel_ReturnsIt()
    {
        store.SetModel("llama3.2:latest");

        Assert.Equal("llama3.2:latest", store.GetModel());
    }

    [Fact]
    public void SetModel_Twice_OverwritesSingleRow()
    {
        store.SetModel("llama3.2:latest");
        store.SetModel("medgemma2:e4b");

        Assert.Equal("medgemma2:e4b", store.GetModel());
        using var db = new SqliteFactory(connection).CreateDbContext();
        var row = Assert.Single(db.AppSettings);
        Assert.Equal("model", row.Key);
    }

    [Fact]
    public void NewStoreInstance_SeesSavedModel()
    {
        store.SetModel("llama3.2:latest");

        var restarted = NewStore();

        Assert.Equal("llama3.2:latest", restarted.GetModel());
    }

    [Fact]
    public void PrepareSchema_RunsOnceAfterSuccess_RetriesAfterFailure()
    {
        var calls = 0;
        var flaky = new EfSettingsStore(new SqliteFactory(connection), db =>
        {
            if (++calls == 1) throw new InvalidOperationException("Datenbank weg");
            db.EnsureCreated();
        });

        Assert.Throws<InvalidOperationException>(() => flaky.GetModel());
        flaky.SetModel("llama3.2:latest");
        flaky.GetModel();

        Assert.Equal(2, calls);
    }
}
