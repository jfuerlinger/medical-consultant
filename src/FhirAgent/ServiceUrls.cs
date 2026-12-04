namespace FhirAgent;

/// <summary>Basis-URLs für FHIR und Ollama: Kommandozeile vor Umgebungsvariable (vom App Host gesetzt) vor Default.</summary>
public static class ServiceUrls
{
    /// <summary>Erster gesetzter Wert aus CLI und Umgebungsvariable, sonst der Default. Leere Werte gelten als nicht gesetzt.</summary>
    public static string Resolve(string? cliValue, string? envValue, string fallback) =>
        !string.IsNullOrWhiteSpace(cliValue) ? cliValue
        : !string.IsNullOrWhiteSpace(envValue) ? envValue
        : fallback;
}
