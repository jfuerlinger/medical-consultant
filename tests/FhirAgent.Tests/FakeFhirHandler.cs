using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace FhirAgent.Tests;

/// <summary>
/// Gefälschter FHIR-Server: liefert pro Ressourcentyp (letztes Pfadsegment, z. B. "Condition")
/// ein fest hinterlegtes Bundle und merkt sich alle angefragten URLs (thread-sicher).
/// </summary>
public sealed class FakeFhirHandler : HttpMessageHandler
{
    readonly ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> responses = new();
    readonly ConcurrentQueue<Uri> requests = new();

    public IReadOnlyList<Uri> Requests => requests.ToList();

    public FakeFhirHandler Respond(string resourceType, params JsonObject[] resources)
    {
        responses[resourceType] = (HttpStatusCode.OK, Bundle(resources));
        return this;
    }

    public FakeFhirHandler Respond(string resourceType, HttpStatusCode status, string body)
    {
        responses[resourceType] = (status, body);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        requests.Enqueue(uri);

        var resourceType = uri.AbsolutePath.TrimEnd('/').Split('/')[^1];
        var (status, body) = responses.TryGetValue(resourceType, out var response)
            ? response
            : (HttpStatusCode.NotFound, $"keine Testantwort für '{resourceType}'");

        return Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/fhir+json"),
        });
    }

    static string Bundle(JsonObject[] resources) => new JsonObject
    {
        ["resourceType"] = "Bundle",
        ["type"] = "searchset",
        ["total"] = resources.Length,
        ["entry"] = new JsonArray(resources.Select(r => (JsonNode)new JsonObject { ["resource"] = r }).ToArray()),
    }.ToJsonString();
}
