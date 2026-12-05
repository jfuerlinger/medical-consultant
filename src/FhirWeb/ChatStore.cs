using System.Collections.Concurrent;
using FhirData;

namespace FhirWeb;

/// <summary>Konfiguration des Chat-Panels: Ollama-URL (OLLAMA_URL). Das Modell kommt aus <see cref="ModelSettings"/>.</summary>
public sealed record ChatSettings(string OllamaUrl);

/// <summary>Eine erfolgreich beantwortete Frage an das Modell.</summary>
public sealed record ChatRound(string Question, string Answer, string Model, DateTimeOffset AskedAt, IReadOnlyList<ToolCallRecord> ToolCalls);

/// <summary>Gesprächsverlauf je Patient; Schlüssel ist die geprüfte patient_id.</summary>
public interface IChatStore
{
    IReadOnlyList<ChatRound> GetRounds(string patientId);
    void Append(string patientId, ChatRound round);
    void Clear(string patientId);
}

/// <summary>Verlauf im Arbeitsspeicher (Singleton): geteilt zwischen Tabs, weg nach einem Neustart.</summary>
public sealed class InMemoryChatStore : IChatStore
{
    readonly ConcurrentDictionary<string, List<ChatRound>> rounds = new();

    public IReadOnlyList<ChatRound> GetRounds(string patientId)
    {
        if (!rounds.TryGetValue(patientId, out var list)) return [];
        lock (list) return [.. list];
    }

    public void Append(string patientId, ChatRound round)
    {
        var list = rounds.GetOrAdd(patientId, _ => []);
        lock (list) list.Add(round);
    }

    public void Clear(string patientId)
    {
        if (!rounds.TryGetValue(patientId, out var list)) return;
        lock (list) list.Clear();
    }
}
