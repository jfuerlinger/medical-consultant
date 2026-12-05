namespace FhirWeb;

/// <summary>Gespeicherte Einstellungen der Web-UI; bisher nur das Modell.</summary>
public interface ISettingsStore
{
    string? GetModel();
    void SetModel(string model);
}

/// <summary>Einstellungen im Arbeitsspeicher (Singleton): weg nach einem Neustart.</summary>
public sealed class InMemorySettingsStore : ISettingsStore
{
    volatile string? model;

    public string? GetModel() => model;

    public void SetModel(string model) => this.model = model;
}

/// <summary>Aktuelles Modell; Failed, wenn der Speicher nicht lesbar war und deshalb der Standard gilt.</summary>
public sealed record CurrentModel(string Model, bool Failed);

public enum SaveModelResult { Saved, Rejected, Failed }

/// <summary>Modellwahl der Web-UI: gespeicherter Wert, sonst der Standard aus Agent:Model. Fehler des Speichers
/// meldet sie dem Aufrufer über das Ergebnis, die Details stehen nur im Log.</summary>
public sealed class ModelSettings(ISettingsStore store, string defaultModel, ILogger<ModelSettings> logger)
{
    public string DefaultModel => defaultModel;

    public CurrentModel GetCurrent()
    {
        try
        {
            return new CurrentModel(store.GetModel() ?? defaultModel, false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Eingestelltes Modell nicht gelesen, es gilt das Standardmodell {Model}", defaultModel);
            return new CurrentModel(defaultModel, true);
        }
    }

    /// <summary>Speichert model nur, wenn es exakt (ordinal) in der frisch von Ollama geholten Liste steht.</summary>
    public SaveModelResult Save(string? model, IReadOnlyList<string> installed)
    {
        if (string.IsNullOrEmpty(model) || !installed.Contains(model, StringComparer.Ordinal))
            return SaveModelResult.Rejected;
        try
        {
            store.SetModel(model);
            return SaveModelResult.Saved;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Modell {Model} nicht gespeichert", model);
            return SaveModelResult.Failed;
        }
    }
}
