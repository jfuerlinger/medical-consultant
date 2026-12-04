using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FhirAgent;

/// <summary>Minimaler Client für Ollama POST /api/chat (nicht-streamend, mit tools).</summary>
public sealed class OllamaClient(HttpClient http)
{
    public sealed record ChatResult(JsonObject Message, int PromptTokens, int OutputTokens, TimeSpan Duration);

    public async Task<ChatResult> ChatAsync(
        string model, JsonArray messages, JsonArray tools, AgentOptions options, CancellationToken ct)
    {
        var request = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages.DeepClone(),
            ["tools"] = tools.DeepClone(),
            ["stream"] = false,
            ["think"] = options.Think,
            ["options"] = new JsonObject
            {
                ["num_ctx"] = options.NumCtx,
                ["temperature"] = options.Temperature,
            },
        };

        var started = DateTime.UtcNow;
        using var response = await http.PostAsJsonAsync("/api/chat", request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Ollama {(int)response.StatusCode}: {body}");

        var json = JsonNode.Parse(body)!.AsObject();
        return new ChatResult(
            json["message"]!.AsObject(),
            json["prompt_eval_count"]?.GetValue<int>() ?? 0,
            json["eval_count"]?.GetValue<int>() ?? 0,
            DateTime.UtcNow - started);
    }
}
