using FhirWeb;

namespace FhirAgent.Tests;

/// <summary>Tests für die Einstellungen im Arbeitsspeicher.</summary>
public class InMemorySettingsStoreTests
{
    readonly InMemorySettingsStore store = new();

    [Fact]
    public void GetModel_Empty_IsNull()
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
    public void SetModel_Twice_Overwrites()
    {
        store.SetModel("llama3.2:latest");
        store.SetModel("medgemma2:e4b");

        Assert.Equal("medgemma2:e4b", store.GetModel());
    }
}
