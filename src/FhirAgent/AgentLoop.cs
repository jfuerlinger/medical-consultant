using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FhirAgent;

public sealed record AgentOptions(
    int MaxIterations = 8,
    int NumCtx = 16384,
    double Temperature = 0.1,
    bool Think = false);

public sealed record AgentRun(
    string Model, string Question, string? Answer, int Iterations, int ToolCalls,
    int PromptTokens, int OutputTokens, TimeSpan Duration, string? Error);

/// <summary>
/// Klassischer Tool-Calling-Loop:
/// Modell fragen → Tool-Calls ausführen → Ergebnisse zurückgeben → bis finale Antwort oder MaxIterations.
/// </summary>
public sealed class AgentLoop(OllamaClient ollama, FhirTools tools, AgentOptions options)
{
    static string SystemPrompt => $"""
        Du bist ein klinischer Assistent mit Lesezugriff auf eine FHIR-Patientenakte (synthetische Testdaten).
        Heute ist der {DateTime.Today:yyyy-MM-dd}.
        Regeln:
        - Beantworte Fragen ausschließlich auf Basis der Daten, die du über die Tools abrufst. Erfinde nichts.
        - Ermittle zuerst mit search_patient die patient_id. Bei mehreren Treffern: nenne sie und frage nach.
        - Rufe die Tools auf, die du für eine vollständige Antwort brauchst, auch mehrere nacheinander.
        - Antworte auf Deutsch, knapp und strukturiert, mit Datumsangaben und Einheiten.
        - Weise auf Auffälligkeiten hin (z. B. Werte außerhalb des Normbereichs, Medikamente ohne passende Diagnose).
        """;

    public async Task<AgentRun> RunAsync(string model, string question, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        int toolCalls = 0, promptTokens = 0, outputTokens = 0;
        var definitions = FhirTools.Definitions;

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = question },
        };

        Log.Header($"{model} · {question}");

        for (var iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            Log.Llm($"Iteration {iteration}/{options.MaxIterations}: sende {messages.Count} Nachrichten an {model} …");

            OllamaClient.ChatResult result;
            try
            {
                result = await ollama.ChatAsync(model, messages, definitions, options, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                Log.Warn(ex.Message);
                return new(model, question, null, iteration, toolCalls, promptTokens, outputTokens, total.Elapsed, ex.Message);
            }

            promptTokens += result.PromptTokens;
            outputTokens += result.OutputTokens;
            Log.Llm($"Antwort nach {result.Duration.TotalSeconds:F1} s (Tokens: {result.PromptTokens} in / {result.OutputTokens} out)");

            var message = result.Message;
            if (message["thinking"]?.GetValue<string>() is { Length: > 0 } thinking)
                Log.Thinking(Log.Preview(thinking, 600));

            // Assistant-Nachricht (inkl. tool_calls) unverändert in den Verlauf übernehmen
            messages.Add(message.DeepClone());

            var calls = message["tool_calls"]?.AsArray();
            if (calls is null || calls.Count == 0)
            {
                var answer = message["content"]?.GetValue<string>()?.Trim();
                Log.Answer(string.IsNullOrEmpty(answer) ? "(leere Antwort)" : answer);
                return new(model, question, answer, iteration, toolCalls, promptTokens, outputTokens, total.Elapsed, null);
            }

            foreach (var call in calls)
            {
                toolCalls++;
                var name = call?["function"]?["name"]?.GetValue<string>() ?? "?";
                var args = ParseArguments(call?["function"]?["arguments"]);
                Log.ToolCall($"{name}({args.ToJsonString()})");

                var output = await tools.ExecuteAsync(name, args, ct);
                Log.ToolResult($"{output.Length} Zeichen: {Log.Preview(output)}");

                messages.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = name, ["content"] = output });
            }
        }

        var error = $"Abbruch: maximale Anzahl von {options.MaxIterations} Iterationen erreicht, keine finale Antwort.";
        Log.Warn(error);
        return new(model, question, null, options.MaxIterations, toolCalls, promptTokens, outputTokens, total.Elapsed, error);
    }

    /// <summary>Ollama liefert arguments als Objekt; manche Modelle liefern einen JSON-String.</summary>
    static JsonObject ParseArguments(JsonNode? node)
    {
        if (node is JsonObject obj) return (JsonObject)obj.DeepClone();
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            try { if (JsonNode.Parse(s) is JsonObject parsed) return parsed; }
            catch (System.Text.Json.JsonException) { Log.Warn($"Ungültige Tool-Argumente: {s}"); }
        }
        return [];
    }
}
