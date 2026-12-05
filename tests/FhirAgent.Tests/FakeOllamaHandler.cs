using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace FhirAgent.Tests;

/// <summary>
/// Gefälschter Ollama-Server: beantwortet POST /api/chat der Reihe nach mit vorgegebenen Assistant-Nachrichten,
/// merkt sich die Request-Bodies und kann stattdessen einen festen Statuscode liefern oder nicht erreichbar sein.
/// </summary>
public sealed class FakeOllamaHandler : HttpMessageHandler
{
    readonly ConcurrentQueue<JsonObject> replies = new();
    readonly ConcurrentQueue<JsonObject> requests = new();
    (HttpStatusCode Status, string Body)? fixedResponse;
    bool unreachable;

    public IReadOnlyList<JsonObject> Requests => requests.ToList();

    /// <summary>Finale Antwort ohne Tool-Aufruf.</summary>
    public FakeOllamaHandler Answer(string content) =>
        Reply(new JsonObject { ["role"] = "assistant", ["content"] = content });

    /// <summary>Antwort, die ein Tool aufruft.</summary>
    public FakeOllamaHandler CallTool(string name, JsonObject arguments) =>
        Reply(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = "",
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
            }),
        });

    public FakeOllamaHandler Reply(JsonObject message)
    {
        replies.Enqueue(message);
        return this;
    }

    public FakeOllamaHandler Status(HttpStatusCode status, string body)
    {
        fixedResponse = (status, body);
        return this;
    }

    public FakeOllamaHandler Unreachable()
    {
        unreachable = true;
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal("/api/chat", request.RequestUri!.AbsolutePath);
        requests.Enqueue(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject());

        if (unreachable) throw new HttpRequestException("Connection refused (ollama.test:11434)");

        var (status, body) = fixedResponse ?? (HttpStatusCode.OK, replies.TryDequeue(out var message)
            ? new JsonObject { ["message"] = message, ["prompt_eval_count"] = 10, ["eval_count"] = 5 }.ToJsonString()
            : throw new InvalidOperationException("keine Testantwort mehr in der Warteschlange"));

        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
