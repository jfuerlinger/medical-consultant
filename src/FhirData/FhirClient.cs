using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FhirData;

/// <summary>Dünner FHIR-R4-REST-Client (nur Suche/Lesen), meldet jede Anfrage an den optionalen Log-Callback.</summary>
public sealed class FhirClient(HttpClient http, Action<string>? log = null)
{
    const int MaxErrorBody = 500;

    /// <summary>
    /// Führt eine Suche aus und liefert die Ressourcen aus Bundle.entry[].resource.
    /// Folgt Bundle.link[next] (Paging), bis maxResources erreicht sind.
    /// </summary>
    public async Task<List<JsonObject>> SearchAsync(string relativeUrl, CancellationToken ct, int maxResources = 1000)
    {
        var resources = new List<JsonObject>();
        string? url = relativeUrl;

        while (url is not null && resources.Count < maxResources)
        {
            var bundle = await GetBundleAsync(url, ct);
            resources.AddRange((bundle["entry"]?.AsArray() ?? [])
                .Select(e => e?["resource"]?.AsObject())
                .OfType<JsonObject>());

            url = (bundle["link"]?.AsArray() ?? [])
                .FirstOrDefault(l => l?["relation"]?.GetValue<string>() == "next")?["url"]?.GetValue<string>();
        }

        return resources.Count > maxResources ? resources.GetRange(0, maxResources) : resources;
    }

    async Task<JsonObject> GetBundleAsync(string url, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var response = await http.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        // Folge-Seiten sind absolute URLs mit _getpages-Token → fürs Log kürzen
        var shown = url.Contains("_getpages=") ? "  ↳ nächste Seite" : $"GET {url}";
        if (!response.IsSuccessStatusCode)
        {
            log?.Invoke($"{shown} → {(int)response.StatusCode} ({sw.ElapsedMilliseconds} ms)");
            throw new InvalidOperationException($"FHIR {(int)response.StatusCode}: {Shorten(body)}");
        }

        var bundle = JsonNode.Parse(body)!.AsObject();
        log?.Invoke($"{shown} → {(int)response.StatusCode}, {bundle["entry"]?.AsArray().Count ?? 0} Ressourcen, " +
                 $"{body.Length / 1024} KB ({sw.ElapsedMilliseconds} ms)");
        return bundle;
    }

    static string Shorten(string text) =>
        text.Length <= MaxErrorBody ? text : text[..MaxErrorBody] + $" … (+{text.Length - MaxErrorBody} Zeichen)";
}
