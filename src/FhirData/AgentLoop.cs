using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;

namespace FhirData;

public sealed record AgentOptions(
    int MaxIterations = 8,
    int NumCtx = 16384,
    double Temperature = 0.1,
    bool Think = false);

public enum AgentErrorKind { None, OllamaUnreachable, ModelNotFound, Timeout, MaxIterations, Other }

/// <summary>Ein ausgeführter Tool-Call: Argumente als kompaktes JSON, Ergebnis wie von FhirTools geliefert.</summary>
public sealed record ToolCallRecord(string Name, string Arguments, string Result, TimeSpan Duration);

/// <summary>Eine frühere Gesprächsrunde; geht ohne Tool-Nachrichten erneut ans Modell.</summary>
public sealed record ChatExchange(string Question, string Answer);

/// <summary>
/// Optionaler Kontext einer Frage: früherer Verlauf, fester Patientenbezug (bereits geprüfte patient_id)
/// und ein Callback, der direkt nach jedem abgeschlossenen Tool-Call aufgerufen wird.
/// </summary>
public sealed record AgentContext(
    IReadOnlyList<ChatExchange>? History = null,
    string? PatientId = null,
    string? PatientName = null,
    Action<ToolCallRecord>? OnToolCall = null);

public sealed record AgentRun(
    string Model, string Question, string? Answer, int Iterations, int ToolCalls,
    int PromptTokens, int OutputTokens, TimeSpan Duration, string? Error,
    AgentErrorKind ErrorKind, IReadOnlyList<ToolCallRecord> ToolCallRecords);

/// <summary>
/// Klassischer Tool-Calling-Loop:
/// Modell fragen → Tool-Calls ausführen → Ergebnisse zurückgeben → bis finale Antwort oder MaxIterations.
/// </summary>
public sealed class AgentLoop(OllamaClient ollama, FhirTools tools, AgentOptions options, IAgentLog? log = null)
{
    /// <summary>Höchstens so viele frühere Runden gehen ans Modell, ältere fallen weg.</summary>
    public const int MaxHistoryTurns = 10;

    readonly IAgentLog log = log ?? NullAgentLog.Instance;

    static string SystemPrompt(string? patientId, string? patientName)
    {
        var patientRule = patientId is null
            ? "- Ermittle zuerst mit search_patient die patient_id. Bei mehreren Treffern: nenne sie und frage nach."
            : $"- Alle Fragen beziehen sich auf den Patienten mit patient_id {patientId}" +
              (string.IsNullOrWhiteSpace(patientName) ? "" : $" ({OneLine(patientName)})") +
              ". Verwende diese patient_id direkt für die Tools; rufe search_patient nicht auf.";

        return $"""
            Du bist ein klinischer Assistent mit Lesezugriff auf eine FHIR-Patientenakte (synthetische Testdaten).
            Heute ist der {DateTime.Today:yyyy-MM-dd}.
            Regeln:
            - Beantworte Fragen ausschließlich auf Basis der Daten, die du über die Tools abrufst. Erfinde nichts.
            {patientRule}
            - Rufe die Tools auf, die du für eine vollständige Antwort brauchst, auch mehrere nacheinander.
            - Antworte auf Deutsch, knapp und strukturiert, mit Datumsangaben und Einheiten.
            - Weise auf Auffälligkeiten hin (z. B. Werte außerhalb des Normbereichs, Medikamente ohne passende Diagnose).
            """;
    }

    static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    public Task<AgentRun> RunAsync(string model, string question, CancellationToken ct) =>
        RunAsync(model, question, new AgentContext(), ct);

    public async Task<AgentRun> RunAsync(string model, string question, AgentContext context, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        int toolCalls = 0, promptTokens = 0, outputTokens = 0;
        var records = new List<ToolCallRecord>();
        var definitions = FhirTools.Definitions;

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt(context.PatientId, context.PatientName) },
        };
        foreach (var turn in (context.History ?? []).TakeLast(MaxHistoryTurns))
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = turn.Question });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = turn.Answer });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = question });

        log.Header($"{model} · {question}");

        for (var iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            log.Llm($"Iteration {iteration}/{options.MaxIterations}: sende {messages.Count} Nachrichten an {model} …");

            OllamaClient.ChatResult result;
            try
            {
                result = await ollama.ChatAsync(model, messages, definitions, options, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                log.Warn(ex.Message);
                var kind = ex switch
                {
                    HttpRequestException => AgentErrorKind.OllamaUnreachable,
                    OllamaException { StatusCode: HttpStatusCode.NotFound } => AgentErrorKind.ModelNotFound,
                    TaskCanceledException when !ct.IsCancellationRequested => AgentErrorKind.Timeout,
                    _ => AgentErrorKind.Other,
                };
                return new(model, question, null, iteration, toolCalls, promptTokens, outputTokens, total.Elapsed, ex.Message, kind, records);
            }

            promptTokens += result.PromptTokens;
            outputTokens += result.OutputTokens;
            log.Llm($"Antwort nach {result.Duration.TotalSeconds:F1} s (Tokens: {result.PromptTokens} in / {result.OutputTokens} out)");

            var message = result.Message;
            if (message["thinking"]?.GetValue<string>() is { Length: > 0 } thinking)
                log.Thinking(thinking);

            // Assistant-Nachricht (inkl. tool_calls) unverändert in den Verlauf übernehmen
            messages.Add(message.DeepClone());

            var calls = message["tool_calls"]?.AsArray();
            if (calls is null || calls.Count == 0)
            {
                var answer = message["content"]?.GetValue<string>()?.Trim();
                log.Answer(string.IsNullOrEmpty(answer) ? "(leere Antwort)" : answer);
                return new(model, question, answer, iteration, toolCalls, promptTokens, outputTokens, total.Elapsed, null, AgentErrorKind.None, records);
            }

            foreach (var call in calls)
            {
                toolCalls++;
                var name = call?["function"]?["name"]?.GetValue<string>() ?? "?";
                var args = ParseArguments(call?["function"]?["arguments"]);
                var argsJson = args.ToJsonString();
                log.ToolCall($"{name}({argsJson})");

                var watch = Stopwatch.StartNew();
                var output = await tools.ExecuteAsync(name, args, ct);
                watch.Stop();
                log.ToolResult(output);

                var record = new ToolCallRecord(name, argsJson, output, watch.Elapsed);
                records.Add(record);
                context.OnToolCall?.Invoke(record);

                messages.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = name, ["content"] = output });
            }
        }

        var error = $"Abbruch: maximale Anzahl von {options.MaxIterations} Iterationen erreicht, keine finale Antwort.";
        log.Warn(error);
        return new(model, question, null, options.MaxIterations, toolCalls, promptTokens, outputTokens, total.Elapsed, error, AgentErrorKind.MaxIterations, records);
    }

    /// <summary>Ollama liefert arguments als Objekt; manche Modelle liefern einen JSON-String.</summary>
    JsonObject ParseArguments(JsonNode? node)
    {
        if (node is JsonObject obj) return (JsonObject)obj.DeepClone();
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            try { if (JsonNode.Parse(s) is JsonObject parsed) return parsed; }
            catch (System.Text.Json.JsonException) { log.Warn($"Ungültige Tool-Argumente: {s}"); }
        }
        return [];
    }
}
