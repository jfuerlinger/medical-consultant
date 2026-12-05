using FhirWeb;
using Microsoft.Extensions.Logging.Abstractions;

namespace FhirAgent.Tests;

/// <summary>Tests für das aktuelle Modell (Standard, gespeicherter Wert) und die Prüfung beim Speichern.</summary>
public class ModelSettingsTests
{
    const string Default = "medgemma2:e4b";
    static readonly string[] Installed = ["medgemma2:e4b", "llama3.2:latest"];

    readonly InMemorySettingsStore store = new();

    ModelSettings NewSettings(ISettingsStore settingsStore) =>
        new(settingsStore, Default, NullLogger<ModelSettings>.Instance);

    /// <summary>Speicher, dessen Datenbank nicht erreichbar ist.</summary>
    sealed class BrokenStore : ISettingsStore
    {
        public string? GetModel() => throw new InvalidOperationException("Datenbank weg");
        public void SetModel(string model) => throw new InvalidOperationException("Datenbank weg");
    }

    [Fact]
    public void GetCurrent_NothingSaved_IsDefault()
    {
        Assert.Equal(new CurrentModel(Default, false), NewSettings(store).GetCurrent());
    }

    [Fact]
    public void GetCurrent_SavedModel_WinsOverDefault()
    {
        store.SetModel("llama3.2:latest");

        Assert.Equal(new CurrentModel("llama3.2:latest", false), NewSettings(store).GetCurrent());
    }

    [Fact]
    public void GetCurrent_StoreThrows_IsDefaultAndFailed()
    {
        Assert.Equal(new CurrentModel(Default, true), NewSettings(new BrokenStore()).GetCurrent());
    }

    [Fact]
    public void Save_ModelFromList_IsSaved()
    {
        var settings = NewSettings(store);

        Assert.Equal(SaveModelResult.Saved, settings.Save("llama3.2:latest", Installed));
        Assert.Equal("llama3.2:latest", store.GetModel());
        Assert.Equal("llama3.2:latest", settings.GetCurrent().Model);
    }

    [Theory]
    [InlineData("gibtsnicht:1b")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("LLAMA3.2:latest")]
    [InlineData("llama3.2")]
    [InlineData(" llama3.2:latest")]
    public void Save_ModelNotInList_IsRejectedAndStoreUnchanged(string? model)
    {
        store.SetModel("medgemma2:e4b");

        Assert.Equal(SaveModelResult.Rejected, NewSettings(store).Save(model, Installed));
        Assert.Equal("medgemma2:e4b", store.GetModel());
    }

    [Fact]
    public void Save_EmptyList_IsRejected()
    {
        Assert.Equal(SaveModelResult.Rejected, NewSettings(store).Save("llama3.2:latest", []));
        Assert.Null(store.GetModel());
    }

    [Fact]
    public void Save_StoreThrows_IsFailed()
    {
        Assert.Equal(SaveModelResult.Failed, NewSettings(new BrokenStore()).Save("llama3.2:latest", Installed));
    }
}
