using FhirWeb;

namespace FhirAgent.Tests;

/// <summary>Tests für den Chat-Verlauf im Arbeitsspeicher.</summary>
public class InMemoryChatStoreTests
{
    readonly InMemoryChatStore store = new();

    static ChatRound Round(string question) =>
        new(question, $"Antwort auf {question}", "testmodell:latest", DateTimeOffset.UnixEpoch,
            [new ToolCallRecord("get_conditions", """{"patient_id":"123"}""", "{}", TimeSpan.FromMilliseconds(400))]);

    [Fact]
    public void GetRounds_UnknownPatient_IsEmpty()
    {
        Assert.Empty(store.GetRounds("123"));
    }

    [Fact]
    public void Append_KeepsOrderPerPatient()
    {
        store.Append("123", Round("Frage 1"));
        store.Append("123", Round("Frage 2"));

        var rounds = store.GetRounds("123");

        Assert.Equal(["Frage 1", "Frage 2"], rounds.Select(r => r.Question));
        Assert.Equal("get_conditions", Assert.Single(rounds[0].ToolCalls).Name);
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
        Assert.Single(store.GetRounds("456"));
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
