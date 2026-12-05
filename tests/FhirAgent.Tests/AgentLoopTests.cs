using System.Net;
using System.Text.Json.Nodes;

namespace FhirAgent.Tests;

/// <summary>Tests für AgentLoop gegen gefälschtes Ollama und gefälschten FHIR-Server (nur synthetische Daten).</summary>
public class AgentLoopTests
{
    const string Model = "testmodell:latest";

    readonly FakeOllamaHandler ollama = new();
    readonly FakeFhirHandler fhir = new();
    readonly AgentLoop agent;

    public AgentLoopTests()
    {
        var ollamaHttp = new HttpClient(ollama) { BaseAddress = new Uri("http://ollama.test:11434") };
        var fhirHttp = new HttpClient(fhir) { BaseAddress = new Uri("http://fhir.test/fhir/") };
        agent = new AgentLoop(new OllamaClient(ollamaHttp), new FhirTools(new FhirClient(fhirHttp)), new AgentOptions(MaxIterations: 3));
    }

    static List<(string Role, string Content)> Messages(JsonObject request) =>
        request["messages"]!.AsArray()
            .Select(m => (m!["role"]!.GetValue<string>(), m["content"]?.GetValue<string>() ?? ""))
            .ToList();

    static JsonObject Condition(string id, string text) => new()
    {
        ["resourceType"] = "Condition",
        ["id"] = id,
        ["clinicalStatus"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["code"] = "active" }) },
        ["code"] = new JsonObject
        {
            ["text"] = text,
            ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://snomed.info/sct", ["code"] = "10001" }),
        },
        ["onsetDateTime"] = "2010-02-01T08:00:00+01:00",
    };

    [Fact]
    public async Task Answer_WithoutToolCall_SetsAnswer()
    {
        ollama.Answer("  Keine Daten nötig.  ");

        var run = await agent.RunAsync(Model, "Hallo?", CancellationToken.None);

        Assert.Equal("Keine Daten nötig.", run.Answer);
        Assert.Equal(0, run.ToolCalls);
        Assert.Empty(run.ToolCallRecords);
        Assert.Equal(AgentErrorKind.None, run.ErrorKind);
        Assert.Null(run.Error);
        Assert.Equal(1, run.Iterations);
    }

    [Fact]
    public async Task ToolCall_IsRecordedAndReportedOncePerCall()
    {
        fhir.Respond("Condition", Condition("c1", "Testdiagnose A"));
        ollama.CallTool("get_conditions", new JsonObject { ["patient_id"] = "123" })
              .CallTool("get_conditions", new JsonObject { ["patient_id"] = "123" })
              .Answer("Testdiagnose A ist aktiv.");
        var reported = new List<ToolCallRecord>();

        var run = await agent.RunAsync(Model, "Welche Diagnosen?", new AgentContext(OnToolCall: reported.Add), CancellationToken.None);

        Assert.Equal("Testdiagnose A ist aktiv.", run.Answer);
        Assert.Equal(2, run.ToolCalls);
        Assert.Equal(2, run.ToolCallRecords.Count);
        var record = run.ToolCallRecords[0];
        Assert.Equal("get_conditions", record.Name);
        Assert.Equal("""{"patient_id":"123"}""", record.Arguments);
        Assert.Contains("Testdiagnose A", record.Result);
        Assert.True(record.Duration >= TimeSpan.Zero);
        Assert.Equal(run.ToolCallRecords, reported);

        // Das Tool-Ergebnis geht als tool-Nachricht zurück ans Modell
        var last = Messages(ollama.Requests[^1]);
        Assert.Contains(last, m => m.Role == "tool" && m.Content == record.Result);
    }

    [Fact]
    public async Task History_IsSentAsUserAssistantMessagesBeforeQuestion()
    {
        ollama.Answer("Davon ist A aktiv.");
        List<ChatExchange> history = [new("Welche Diagnosen?", "A und B."), new("Seit wann?", "Seit 2010.")];

        await agent.RunAsync(Model, "Welche davon sind aktiv?", new AgentContext(History: history), CancellationToken.None);

        var messages = Messages(Assert.Single(ollama.Requests));
        Assert.Equal("system", messages[0].Role);
        Assert.Equal(
            [("user", "Welche Diagnosen?"), ("assistant", "A und B."), ("user", "Seit wann?"), ("assistant", "Seit 2010."), ("user", "Welche davon sind aktiv?")],
            messages.Skip(1));
    }

    [Fact]
    public async Task History_LongerThanLimit_SendsOnlyLastTurns()
    {
        ollama.Answer("ok");
        var history = Enumerable.Range(1, AgentLoop.MaxHistoryTurns + 3).Select(i => new ChatExchange($"Frage {i}", $"Antwort {i}")).ToList();

        await agent.RunAsync(Model, "Neue Frage", new AgentContext(History: history), CancellationToken.None);

        var messages = Messages(Assert.Single(ollama.Requests));
        Assert.Equal(1 + 2 * AgentLoop.MaxHistoryTurns + 1, messages.Count);
        Assert.Equal(("user", "Frage 4"), messages[1]);
        Assert.Equal(("assistant", $"Antwort {AgentLoop.MaxHistoryTurns + 3}"), messages[^2]);
        Assert.DoesNotContain(messages, m => m.Content is "Frage 3" or "Antwort 3");
    }

    [Fact]
    public async Task PatientContext_SystemPromptNamesPatientId_WithoutSearchPatientRule()
    {
        ollama.Answer("ok");

        await agent.RunAsync(Model, "Welche Diagnosen?", new AgentContext(PatientId: "abc-123", PatientName: "Maria\nHuber"), CancellationToken.None);

        var system = Messages(Assert.Single(ollama.Requests))[0].Content;
        Assert.Contains("patient_id abc-123 (Maria Huber)", system);
        Assert.Contains("rufe search_patient nicht auf", system);
        Assert.DoesNotContain("Ermittle zuerst mit search_patient", system);
        Assert.Contains("Erfinde nichts.", system);
    }

    [Fact]
    public async Task WithoutPatientContext_SystemPromptAsksForSearchPatient()
    {
        ollama.Answer("ok");

        await agent.RunAsync(Model, "Welche Diagnosen hat Maria Huber?", CancellationToken.None);

        var system = Messages(Assert.Single(ollama.Requests))[0].Content;
        Assert.Contains("Ermittle zuerst mit search_patient die patient_id.", system);
        Assert.DoesNotContain("rufe search_patient nicht auf", system);
    }

    [Fact]
    public async Task OllamaUnreachable_ReturnsErrorKind()
    {
        ollama.Unreachable();

        var run = await agent.RunAsync(Model, "Frage", CancellationToken.None);

        Assert.Equal(AgentErrorKind.OllamaUnreachable, run.ErrorKind);
        Assert.Null(run.Answer);
        Assert.Equal("Connection refused (ollama.test:11434)", run.Error);
    }

    [Fact]
    public async Task ModelNotFound_404_ReturnsErrorKind_KeepsMessage()
    {
        const string body = """{"error":"model 'testmodell:latest' not found"}""";
        ollama.Status(HttpStatusCode.NotFound, body);

        var run = await agent.RunAsync(Model, "Frage", CancellationToken.None);

        Assert.Equal(AgentErrorKind.ModelNotFound, run.ErrorKind);
        Assert.Null(run.Answer);
        Assert.Equal($"Ollama 404: {body}", run.Error);
    }

    [Fact]
    public async Task OtherOllamaStatus_ReturnsOther()
    {
        ollama.Status(HttpStatusCode.InternalServerError, "kaputt");

        var run = await agent.RunAsync(Model, "Frage", CancellationToken.None);

        Assert.Equal(AgentErrorKind.Other, run.ErrorKind);
        Assert.Equal("Ollama 500: kaputt", run.Error);
    }

    [Fact]
    public async Task MaxIterations_ReturnsErrorKind()
    {
        fhir.Respond("Condition");
        for (var i = 0; i < 3; i++) ollama.CallTool("get_conditions", new JsonObject { ["patient_id"] = "123" });

        var run = await agent.RunAsync(Model, "Frage", CancellationToken.None);

        Assert.Equal(AgentErrorKind.MaxIterations, run.ErrorKind);
        Assert.Null(run.Answer);
        Assert.Equal("Abbruch: maximale Anzahl von 3 Iterationen erreicht, keine finale Antwort.", run.Error);
        Assert.Equal(3, run.ToolCallRecords.Count);
    }
}
